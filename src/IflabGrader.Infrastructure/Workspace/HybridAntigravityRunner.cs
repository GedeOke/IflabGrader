using System.Diagnostics;
using System.Text;
using System.Text.Json;
using IflabGrader.Core.Config;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Workspace;

public sealed class HybridAntigravityRunner : IAntigravityRunner
{
    private readonly AntigravitySettings _settings;
    private readonly HttpClient _httpClient;
    private readonly ILogger<HybridAntigravityRunner> _logger;
    private readonly Func<string, string?> _getEnv;
    private readonly Func<string, bool> _cliExists;

    public HybridAntigravityRunner(
        AntigravitySettings settings,
        HttpClient httpClient,
        ILogger<HybridAntigravityRunner> logger,
        Func<string, string?>? getEnv = null,
        Func<string, bool>? cliExists = null)
    {
        _settings = settings;
        _httpClient = httpClient;
        _logger = logger;
        _getEnv = getEnv ?? Environment.GetEnvironmentVariable;
        _cliExists = cliExists ?? CheckExecutableOnPath;
    }

    public async Task<AntigravityRunResult> RunGradingAsync(
        string projectRoot,
        IReadOnlyList<string> batchIds,
        CancellationToken ct = default)
    {
        var prompt = BuildGradingPrompt(projectRoot, batchIds);
        var mode = (_settings.RunnerMode ?? "Auto").Trim();

        var allowCli = mode.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("Cli", StringComparison.OrdinalIgnoreCase);
        var allowApi = mode.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("ConversationApi", StringComparison.OrdinalIgnoreCase);

        if (allowCli && !string.IsNullOrWhiteSpace(_settings.CliCommand) && _cliExists(_settings.CliCommand))
        {
            return await RunViaCliPerBatchAsync(projectRoot, batchIds, ct);
        }

        var lsAddress = _getEnv("ANTIGRAVITY_LS_ADDRESS");
        var csrfToken = _getEnv("ANTIGRAVITY_CSRF_TOKEN");
        if (allowApi && !string.IsNullOrWhiteSpace(lsAddress) && !string.IsNullOrWhiteSpace(csrfToken))
        {
            return await RunViaConversationApiAsync(lsAddress!, csrfToken!, batchIds, prompt, ct);
        }

        _logger.LogInformation("No automated Antigravity runner available (CLI '{Cli}' not found and ANTIGRAVITY_LS_ADDRESS not set). Falling back to manual mode.", _settings.CliCommand);
        return new AntigravityRunResult(
            ExecutedAutomatically: false,
            ModeUsed: "Manual",
            ConversationId: null,
            Message: $"CLI '{_settings.CliCommand}' tidak ditemukan dan ANTIGRAVITY_LS_ADDRESS tidak aktif; beralih ke mode manual.");
    }

    private async Task<AntigravityRunResult> RunViaCliPerBatchAsync(
        string projectRoot,
        IReadOnlyList<string> batchIds,
        CancellationToken ct)
    {
        var completed = 0;
        for (var i = 0; i < batchIds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var batchId = batchIds[i];
            var batchPrompt = BuildSingleBatchPrompt(projectRoot, batchId);
            var escapedPrompt = batchPrompt.Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
            var args = _settings.CliArgsTemplate
                .Replace("{projectRoot}", projectRoot, StringComparison.OrdinalIgnoreCase)
                .Replace("{prompt}", escapedPrompt, StringComparison.OrdinalIgnoreCase);

            _logger.LogInformation("[{Index}/{Total}] Invoking Antigravity CLI '{Cmd}' for batch '{BatchId}'.",
                i + 1, batchIds.Count, _settings.CliCommand, batchId);

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _settings.CliCommand,
                    Arguments = args,
                    WorkingDirectory = projectRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, _settings.TimeoutMinutes)));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();

            if (!string.IsNullOrWhiteSpace(stdout))
            {
                var snippet = stdout.Length > 400 ? stdout[..400] + "..." : stdout;
                _logger.LogInformation("Batch '{BatchId}' CLI stdout: {Stdout}", batchId, snippet);
            }

            if (!string.IsNullOrWhiteSpace(stderr))
            {
                _logger.LogWarning("Batch '{BatchId}' CLI stderr: {Stderr}", batchId, stderr);
            }

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"Antigravity CLI exited with code {proc.ExitCode} on batch '{batchId}': {stderr}");
            }

            completed++;
        }

        _logger.LogInformation("Antigravity CLI finished {Count}/{Total} batches.", completed, batchIds.Count);
        return new AntigravityRunResult(true, "Cli", null, $"Penilaian otomatis via Antigravity CLI selesai ({completed}/{batchIds.Count} batch).");
    }

    private async Task<AntigravityRunResult> RunViaConversationApiAsync(
        string lsAddress,
        string csrfToken,
        IReadOnlyList<string> batchIds,
        string prompt,
        CancellationToken ct)
    {
        var baseUrl = lsAddress.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? lsAddress.TrimEnd('/')
            : $"http://{lsAddress.TrimEnd('/')}";

        var createUrl = baseUrl + "/" + _settings.Endpoints.CreateConversationPath.TrimStart('/');
        var getUrl = baseUrl + "/" + _settings.Endpoints.GetConversationPath.TrimStart('/');

        var projectId = !string.IsNullOrWhiteSpace(_settings.ProjectId)
            ? _settings.ProjectId
            : _getEnv("ANTIGRAVITY_PROJECT_ID");

        var createPayload = new Dictionary<string, object?>
        {
            ["title"] = $"IFLab Auto-Grade ({string.Join(", ", batchIds.Take(3))})",
            ["model"] = string.IsNullOrWhiteSpace(_settings.Model) ? "flash" : _settings.Model,
            ["tags"] = new[] { "iflab-grader", "automation" },
            ["prompt"] = new[] { new { text = prompt } }
        };
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            createPayload["projectId"] = projectId;
        }

        var createJson = await PostConnectJsonAsync(createUrl, csrfToken, createPayload, ct);
        using var createDoc = JsonDocument.Parse(createJson);
        var convId = createDoc.RootElement.GetProperty("conversation").GetProperty("id").GetString()
            ?? throw new InvalidOperationException("CreateConversation response missing conversation.id.");

        _logger.LogInformation("Started Antigravity Conversation {ConversationId} for {BatchCount} batches.", convId, batchIds.Count);

        var deadline = DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, _settings.TimeoutMinutes));
        var pollDelay = TimeSpan.FromSeconds(Math.Max(1, _settings.PollIntervalSeconds));

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var getJson = await PostConnectJsonAsync(getUrl, csrfToken, new { conversationId = convId }, ct);
            using var getDoc = JsonDocument.Parse(getJson);
            var runState = getDoc.RootElement.GetProperty("state").GetProperty("runState").GetString() ?? string.Empty;

            if (string.Equals(runState, "RUN_STATE_IDLE", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Antigravity Conversation {ConversationId} reached RUN_STATE_IDLE.", convId);
                return new AntigravityRunResult(true, "ConversationApi", convId, $"Penilaian otomatis via Antigravity selesai (conversation {convId}).");
            }

            if (string.Equals(runState, "RUN_STATE_CANCELLING", StringComparison.OrdinalIgnoreCase))
            {
                return new AntigravityRunResult(false, "ConversationApi", convId, $"Conversation {convId} dibatalkan.");
            }

            await Task.Delay(pollDelay, ct);
        }

        throw new TimeoutException($"Antigravity Conversation {convId} did not finish within {_settings.TimeoutMinutes} minutes.");
    }

    private async Task<string> PostConnectJsonAsync(string url, string csrfToken, object payload, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("Connect-Protocol-Version", "1");
        req.Headers.Add("x-antigravity-csrf-token", csrfToken);

        using var resp = await _httpClient.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private string BuildSingleBatchPrompt(string projectRoot, string batchId)
    {
        var batchDir = Path.Combine(projectRoot, "batches", batchId);
        return $"Langsung kerjakan tanpa bertanya. Fokus HANYA pada 1 batch di folder '{batchDir}'. "
             + $"1) Baca '{Path.Combine(batchDir, "batch-manifest.json")}', '{Path.Combine(batchDir, "soal", "intro.md")}', dan '{Path.Combine(batchDir, "grades-draft.json")}'. "
             + $"2) Baca SEMUA file PDF di '{Path.Combine(batchDir, "submissions")}' untuk entry yang workStatus='NeedsAiGrading' dan finalScore=null. "
             + $"3) Terapkan aturan: {_settings.PromptInstructions} "
             + $"4) Tulis hasil penilaian langsung ke '{Path.Combine(batchDir, "grades-draft.json")}' (JSON valid, jangan ubah userId/sheetNpm/moodleNpm/studentName/sheetRow/targetCellA1/targetColumnIndex/matchStatus/workStatus). "
             + "5) Jawab singkat 'DONE' setelah file tersimpan.";
    }

    private string BuildGradingPrompt(string projectRoot, IReadOnlyList<string> batchIds)
    {
        var batchList = string.Join(", ", batchIds);
        return $"Kerjakan penilaian otomatis di folder project '{projectRoot}' untuk batch berikut: {batchList}. "
             + "Baca batch-manifest.json, folder soal/, dan seluruh PDF di submissions/ tiap batch. "
             + $"{_settings.PromptInstructions} "
             + "Tulis seluruh hasil langsung ke file grades-draft.json masing-masing batch dalam format JSON valid tanpa mengubah field identitas.";
    }

    private static bool CheckExecutableOnPath(string command)
    {
        if (File.Exists(command)) return true;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var exts = new[] { "", ".exe", ".cmd", ".bat" };

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in exts)
            {
                var candidate = Path.Combine(dir.Trim(), command + ext);
                if (File.Exists(candidate)) return true;
            }
        }

        return false;
    }
}
