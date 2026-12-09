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
    private readonly Func<string, string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>> _runProcess;

    public HybridAntigravityRunner(
        AntigravitySettings settings,
        HttpClient httpClient,
        ILogger<HybridAntigravityRunner> logger,
        Func<string, string?>? getEnv = null,
        Func<string, bool>? cliExists = null,
        Func<string, string, string, CancellationToken, Task<(int ExitCode, string Stdout, string Stderr)>>? runProcess = null)
    {
        _settings = settings;
        _httpClient = httpClient;
        _logger = logger;
        _getEnv = getEnv ?? Environment.GetEnvironmentVariable;
        _cliExists = cliExists ?? CheckExecutableOnPath;
        _runProcess = runProcess ?? RunProcessAsync;
    }

    public async Task<AntigravityRunResult> RunGradingAsync(
        string projectRoot,
        IReadOnlyList<string> batchIds,
        CancellationToken ct = default,
        Action<AntigravityBatchProgress>? onProgress = null)
    {
        var prompt = BuildGradingPrompt(projectRoot, batchIds);
        var mode = (_settings.RunnerMode ?? "Auto").Trim();

        var allowCli = mode.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("Cli", StringComparison.OrdinalIgnoreCase);
        var allowApi = mode.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("ConversationApi", StringComparison.OrdinalIgnoreCase);

        if (allowCli && !string.IsNullOrWhiteSpace(_settings.CliCommand) && _cliExists(_settings.CliCommand))
        {
            return await RunViaCliPerBatchAsync(projectRoot, batchIds, onProgress, ct);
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

    public string ResolveEffortForBatch(string batchId) =>
        batchId.EndsWith("_LA", StringComparison.OrdinalIgnoreCase)
            ? (string.IsNullOrWhiteSpace(_settings.LaporanAkhirEffort) ? "medium" : _settings.LaporanAkhirEffort)
            : (string.IsNullOrWhiteSpace(_settings.ActivityEffort) ? "low" : _settings.ActivityEffort);

    public static IReadOnlyList<string> ParseAvailableModels(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return [];
        }

        var models = new List<string>();
        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("Fetching", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tabIdx = line.IndexOf('\t');
            var candidate = tabIdx > 0 ? line[..tabIdx].Trim() : line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            if (!string.IsNullOrWhiteSpace(candidate) && candidate.Contains('-') && !models.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                models.Add(candidate);
            }
        }

        return models;
    }

    public string? ResolveModelForBatch(string batchId, IReadOnlyList<string> availableModels)
    {
        var effort = ResolveEffortForBatch(batchId);
        var configured = _settings.Model?.Trim();

        if (string.IsNullOrWhiteSpace(configured) || configured.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var suffix = "-" + effort;
            var effortMatches = availableModels
                .Where(m => m.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (effortMatches.Count == 0)
            {
                return null;
            }

            string[] preferredFamilies = ["carbon", "hydrogen", "neon"];
            foreach (var family in preferredFamilies)
            {
                var preferred = effortMatches.FirstOrDefault(m => m.Contains(family, StringComparison.OrdinalIgnoreCase));
                if (preferred is not null)
                {
                    return preferred;
                }
            }

            return effortMatches[0];
        }

        var exact = availableModels.FirstOrDefault(m => m.Equals(configured, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var withEffort = $"{configured}-{effort}";
        var familyMatch = availableModels.FirstOrDefault(m => m.Equals(withEffort, StringComparison.OrdinalIgnoreCase));
        return familyMatch ?? configured;
    }

    public string FormatCliArguments(
        string projectRoot,
        string batchId,
        string prompt,
        IReadOnlyList<string>? availableModels = null)
    {
        var escapedPrompt = prompt.Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        var effort = ResolveEffortForBatch(batchId);
        var resolvedModel = ResolveModelForBatch(batchId, availableModels ?? []);
        var modelFlag = string.IsNullOrWhiteSpace(resolvedModel) ? string.Empty : $"--model {resolvedModel}";

        var formatted = _settings.CliArgsTemplate
            .Replace("{modelFlag}", modelFlag, StringComparison.OrdinalIgnoreCase)
            .Replace("{model}", resolvedModel ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{effort}", effort, StringComparison.OrdinalIgnoreCase)
            .Replace("{projectRoot}", projectRoot, StringComparison.OrdinalIgnoreCase)
            .Replace("{prompt}", escapedPrompt, StringComparison.OrdinalIgnoreCase);

        while (formatted.Contains("  ", StringComparison.Ordinal))
        {
            formatted = formatted.Replace("  ", " ", StringComparison.Ordinal);
        }

        return formatted.Trim();
    }

    private async Task<IReadOnlyList<string>> DiscoverAvailableModelsAsync(string projectRoot, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            var (exitCode, stdout, _) = await _runProcess(_settings.CliCommand, "models", projectRoot, timeoutCts.Token);
            if (exitCode != 0)
            {
                _logger.LogWarning("Antigravity CLI 'models' discovery exited with code {ExitCode}; using CLI default model.", exitCode);
                return [];
            }

            var models = ParseAvailableModels(stdout);
            _logger.LogInformation("Discovered {Count} Antigravity CLI models.", models.Count);
            return models;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Antigravity CLI 'models' discovery failed; using CLI default model.");
            return [];
        }
    }

    private async Task<AntigravityRunResult> RunViaCliPerBatchAsync(
        string projectRoot,
        IReadOnlyList<string> batchIds,
        Action<AntigravityBatchProgress>? onProgress,
        CancellationToken ct)
    {
        var maxConcurrency = Math.Max(1, _settings.MaxConcurrency);
        var maxAttempts = 1 + Math.Max(0, _settings.MaxRetries);
        var availableModels = await DiscoverAvailableModelsAsync(projectRoot, ct);
        var completed = 0;
        var active = 0;
        var failed = 0;
        var total = batchIds.Count;

        _logger.LogInformation("Starting parallel Antigravity CLI grading for {Total} batches (MaxConcurrency={MaxConcurrency}, MaxRetries={MaxRetries}, ModelSetting={ModelSetting}).",
            total, maxConcurrency, maxAttempts - 1, _settings.Model);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxConcurrency,
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(batchIds, parallelOptions, async (batchId, token) =>
        {
            var batchPrompt = BuildSingleBatchPrompt(projectRoot, batchId);
            var resolvedModel = ResolveModelForBatch(batchId, availableModels);
            var args = FormatCliArguments(projectRoot, batchId, batchPrompt, availableModels);
            var succeeded = false;

            Interlocked.Increment(ref active);
            try
            {
                for (var attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    var statusLabel = attempt == 1 ? "Running" : $"Retrying ({attempt}/{maxAttempts})";
                    onProgress?.Invoke(new AntigravityBatchProgress(
                        batchId, Volatile.Read(ref completed), Volatile.Read(ref active), total, Volatile.Read(ref failed), statusLabel));

                    _logger.LogInformation("Invoking Antigravity CLI '{Cmd}' for batch '{BatchId}' (model={Model}, attempt={Attempt}/{MaxAttempts}).",
                        _settings.CliCommand, batchId, resolvedModel ?? "cli-default", attempt, maxAttempts);

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeoutCts.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, _settings.TimeoutMinutes)));

                    try
                    {
                        var (exitCode, stdout, stderr) = await _runProcess(_settings.CliCommand, args, projectRoot, timeoutCts.Token);

                        if (!string.IsNullOrWhiteSpace(stdout))
                        {
                            var snippet = stdout.Length > 400 ? stdout[..400] + "..." : stdout;
                            _logger.LogInformation("Batch '{BatchId}' CLI stdout: {Stdout}", batchId, snippet);
                        }

                        if (!string.IsNullOrWhiteSpace(stderr))
                        {
                            _logger.LogWarning("Batch '{BatchId}' CLI stderr: {Stderr}", batchId, stderr);
                        }

                        if (exitCode != 0)
                        {
                            _logger.LogWarning("Batch '{BatchId}' exited with code {ExitCode} on attempt {Attempt}/{MaxAttempts}.",
                                batchId, exitCode, attempt, maxAttempts);
                            continue;
                        }

                        if (HasPendingAiEntries(projectRoot, batchId))
                        {
                            _logger.LogWarning("Batch '{BatchId}' still has pending AI entries after attempt {Attempt}/{MaxAttempts}.",
                                batchId, attempt, maxAttempts);
                            continue;
                        }

                        succeeded = true;
                        break;
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        _logger.LogWarning("Batch '{BatchId}' timed out after {Minutes} minutes on attempt {Attempt}/{MaxAttempts}.",
                            batchId, _settings.TimeoutMinutes, attempt, maxAttempts);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Batch '{BatchId}' failed on attempt {Attempt}/{MaxAttempts}.",
                            batchId, attempt, maxAttempts);
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }

            if (succeeded)
            {
                var doneNow = Interlocked.Increment(ref completed);
                _logger.LogInformation("Completed batch '{BatchId}' ({Done}/{Total}).", batchId, doneNow, total);
                onProgress?.Invoke(new AntigravityBatchProgress(
                    batchId, doneNow, Volatile.Read(ref active), total, Volatile.Read(ref failed), "Done"));
            }
            else
            {
                var failNow = Interlocked.Increment(ref failed);
                _logger.LogError("Batch '{BatchId}' failed after {MaxAttempts} attempt(s).", batchId, maxAttempts);
                onProgress?.Invoke(new AntigravityBatchProgress(
                    batchId, Volatile.Read(ref completed), Volatile.Read(ref active), total, failNow, "Failed"));
            }
        });

        _logger.LogInformation("Antigravity CLI finished {Completed}/{Total} batches (failed={Failed}).", completed, total, failed);
        var summary = failed == 0
            ? $"Penilaian otomatis via Antigravity CLI selesai ({completed}/{total} batch, paralel x{maxConcurrency})."
            : $"Penilaian otomatis selesai sebagian ({completed}/{total} berhasil, {failed} gagal setelah retry; paralel x{maxConcurrency}).";
        return new AntigravityRunResult(true, "Cli", null, summary);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.Start();
        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();
            return (proc.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best-effort cleanup of timed-out child process tree.
            }

            throw;
        }
    }

    private static bool HasPendingAiEntries(string projectRoot, string batchId)
    {
        var batchDir = Path.Combine(projectRoot, "batches", batchId);
        var draftPath = Path.Combine(batchDir, "grades-draft.json");
        if (!File.Exists(draftPath))
        {
            return Directory.Exists(batchDir);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(draftPath));
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var entry in entries.EnumerateArray())
            {
                var status = entry.TryGetProperty("workStatus", out var ws) ? ws.GetString() : null;
                if (!string.Equals(status, "NeedsAiGrading", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!entry.TryGetProperty("finalScore", out var fs) || fs.ValueKind == JsonValueKind.Null)
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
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
             + $"1) Baca '{Path.Combine(batchDir, "batch-manifest.json")}', '{Path.Combine(batchDir, "soal", "intro.md")}', SEMUA file gambar/lampiran soal dari PJ yang ada di folder '{Path.Combine(batchDir, "soal")}', dan '{Path.Combine(batchDir, "grades-draft.json")}'. "
             + $"2) Baca SEMUA file PDF asli di '{Path.Combine(batchDir, "submissions")}' (termasuk teks dan seluruh screenshot listing kode serta output) untuk entry yang workStatus='NeedsAiGrading' dan finalScore=null. Khusus Laporan Akhir (LA), jika folder '{Path.Combine(batchDir, "submissions", "reference")}' ada, bandingkan juga dengan seluruh PDF di dalamnya khusus untuk deteksi plagiat lintas hari (jangan mengubah nilai entry yang workStatus='AlreadyGraded'). "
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
