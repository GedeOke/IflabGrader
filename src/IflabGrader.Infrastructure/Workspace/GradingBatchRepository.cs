using System.Text.Json;
using System.Text.Json.Serialization;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Workspace;

public sealed class GradingBatchRepository : IGradingBatchRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AntigravitySettings _agy;
    private readonly GradingSettings _grading;
    private readonly ILogger<GradingBatchRepository> _logger;

    public GradingBatchRepository(
        AntigravitySettings agy,
        GradingSettings grading,
        ILogger<GradingBatchRepository> logger)
    {
        _agy = agy;
        _grading = grading;
        _logger = logger;
    }

    public string ProjectRoot => Path.Combine(_agy.WorkspaceRoot, _agy.ProjectName);
    public string BatchesRoot => Path.Combine(ProjectRoot, "batches");

    public async Task EnsureWorkspacePromptsAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(ProjectRoot);
        var rulesDir = Path.Combine(ProjectRoot, ".agent", "rules");
        Directory.CreateDirectory(rulesDir);
        Directory.CreateDirectory(BatchesRoot);

        var rulePath = Path.Combine(rulesDir, "iflab-grading.md");
        var promptPath = Path.Combine(ProjectRoot, "GRADING_PROMPT.md");

        await File.WriteAllTextAsync(rulePath, AntigravityPromptWriter.BuildWorkspaceRuleMarkdown(_agy, _grading), ct);
        await File.WriteAllTextAsync(promptPath, AntigravityPromptWriter.BuildPromptMarkdown(_agy, _grading), ct);

        _logger.LogInformation("Ensured Antigravity workspace prompts at {ProjectRoot}.", ProjectRoot);
    }

    public async Task<string> SaveBatchAsync(
        BatchManifest manifest,
        GradeDraftFile draft,
        string introMarkdown,
        IReadOnlyDictionary<string, byte[]> introAttachments,
        IReadOnlyDictionary<string, byte[]> studentPdfs,
        CancellationToken ct = default)
    {
        await EnsureWorkspacePromptsAsync(ct);

        var batchDir = Path.Combine(BatchesRoot, manifest.BatchId);
        var soalDir = Path.Combine(batchDir, "soal");
        var subDir = Path.Combine(batchDir, "submissions");

        Directory.CreateDirectory(soalDir);
        Directory.CreateDirectory(subDir);

        await File.WriteAllTextAsync(Path.Combine(soalDir, "intro.md"), introMarkdown ?? string.Empty, ct);

        foreach (var att in introAttachments)
        {
            var attName = SanitizeFileName(att.Key);
            var attPath = Path.Combine(soalDir, attName);
            await File.WriteAllBytesAsync(attPath, att.Value, ct);
            await TryWriteExtractedTextSidecarAsync(attPath, att.Value, ct);
        }

        foreach (var pdf in studentPdfs)
        {
            var pdfName = SanitizeFileName(pdf.Key);
            var pdfPath = Path.Combine(subDir, pdfName);
            await File.WriteAllBytesAsync(pdfPath, pdf.Value, ct);
            await TryWriteExtractedTextSidecarAsync(pdfPath, pdf.Value, ct);
        }

        await File.WriteAllTextAsync(
            Path.Combine(batchDir, "batch-manifest.json"),
            JsonSerializer.Serialize(manifest, JsonOptions),
            ct);

        var draftPath = Path.Combine(batchDir, "grades-draft.json");
        if (!File.Exists(draftPath))
        {
            await File.WriteAllTextAsync(draftPath, JsonSerializer.Serialize(draft, JsonOptions), ct);
        }

        _logger.LogInformation("Saved batch '{BatchId}' ({PdfCount} PDFs) to {BatchDir}.", manifest.BatchId, studentPdfs.Count, batchDir);
        return batchDir;
    }

    public Task<IReadOnlyList<string>> ListBatchIdsAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(BatchesRoot))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        var ids = Directory.GetDirectories(BatchesRoot)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToList();

        return Task.FromResult<IReadOnlyList<string>>(ids);
    }

    public async Task<BatchManifest> LoadBatchManifestAsync(string batchId, CancellationToken ct = default)
    {
        var path = Path.Combine(BatchesRoot, batchId, "batch-manifest.json");
        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<BatchManifest>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Invalid batch-manifest.json at '{path}'.");
    }

    public async Task<GradeDraftFile> LoadGradeDraftAsync(string batchId, CancellationToken ct = default)
    {
        var path = Path.Combine(BatchesRoot, batchId, "grades-draft.json");
        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<GradeDraftFile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Invalid grades-draft.json at '{path}'.");
    }

    public Task<string> ArchiveBatchAsync(string batchId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sourceDir = Path.Combine(BatchesRoot, batchId);
        if (!Directory.Exists(sourceDir))
        {
            throw new DirectoryNotFoundException($"Batch directory not found: '{sourceDir}'.");
        }

        var archiveRoot = Path.Combine(ProjectRoot, "archive");
        Directory.CreateDirectory(archiveRoot);

        var destDir = Path.Combine(archiveRoot, batchId);
        if (Directory.Exists(destDir))
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            destDir = Path.Combine(archiveRoot, $"{batchId}_{stamp}");
        }

        Directory.Move(sourceDir, destDir);
        _logger.LogInformation("Archived batch '{BatchId}' to '{DestDir}'.", batchId, destDir);
        return Task.FromResult(destDir);
    }

    private static async Task TryWriteExtractedTextSidecarAsync(string filePath, byte[] bytes, CancellationToken ct)
    {
        if (!filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var extracted = PdfTextExtractor.TryExtractText(bytes);
        if (string.IsNullOrWhiteSpace(extracted))
        {
            return;
        }

        var txtPath = Path.ChangeExtension(filePath, ".txt");
        await File.WriteAllTextAsync(txtPath, extracted, ct);
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "file.bin" : cleaned;
    }
}
