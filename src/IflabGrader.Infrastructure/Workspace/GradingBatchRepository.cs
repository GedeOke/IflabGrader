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
        CancellationToken ct = default,
        IReadOnlyDictionary<string, byte[]>? referencePdfs = null)
    {
        await EnsureWorkspacePromptsAsync(ct);

        ValidateBatchId(manifest.BatchId);
        var batchDir = Path.Combine(BatchesRoot, manifest.BatchId);
        var soalDir = Path.Combine(batchDir, "soal");
        var subDir = Path.Combine(batchDir, "submissions");

        Directory.CreateDirectory(soalDir);
        Directory.CreateDirectory(subDir);

        await File.WriteAllTextAsync(Path.Combine(soalDir, "intro.md"), introMarkdown ?? string.Empty, ct);

        foreach (var att in introAttachments)
        {
            await File.WriteAllBytesAsync(Path.Combine(soalDir, SanitizeFileName(att.Key)), att.Value, ct);
        }

        foreach (var pdf in studentPdfs)
        {
            await File.WriteAllBytesAsync(Path.Combine(subDir, SanitizeFileName(pdf.Key)), pdf.Value, ct);
        }

        if (referencePdfs is { Count: > 0 })
        {
            var refDir = Path.Combine(subDir, "reference");
            Directory.CreateDirectory(refDir);
            foreach (var refPdf in referencePdfs)
            {
                await File.WriteAllBytesAsync(Path.Combine(refDir, SanitizeFileName(refPdf.Key)), refPdf.Value, ct);
            }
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
        else
        {
            var existingJson = await File.ReadAllTextAsync(draftPath, ct);
            var existing = JsonSerializer.Deserialize<GradeDraftFile>(existingJson, JsonOptions);
            if (existing is not null)
            {
                var merged = MergeDraftOnRefetch(existing, draft);
                await File.WriteAllTextAsync(draftPath, JsonSerializer.Serialize(merged, JsonOptions), ct);
            }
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
        ValidateBatchId(batchId);
        var path = Path.Combine(BatchesRoot, batchId, "batch-manifest.json");
        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<BatchManifest>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Invalid batch-manifest.json at '{path}'.");
    }

    public async Task<GradeDraftFile> LoadGradeDraftAsync(string batchId, CancellationToken ct = default)
    {
        ValidateBatchId(batchId);
        var path = Path.Combine(BatchesRoot, batchId, "grades-draft.json");
        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<GradeDraftFile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Invalid grades-draft.json at '{path}'.");
    }

    public async Task SaveGradeDraftAsync(string batchId, GradeDraftFile draft, CancellationToken ct = default)
    {
        ValidateBatchId(batchId);
        draft.UpdatedAt = DateTimeOffset.UtcNow;
        var path = Path.Combine(BatchesRoot, batchId, "grades-draft.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(draft, JsonOptions), ct);
        _logger.LogInformation("Updated grades-draft.json for batch '{BatchId}'.", batchId);
    }

    public Task<string> ArchiveBatchAsync(string batchId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ValidateBatchId(batchId);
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

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static void ValidateBatchId(string batchId)
    {
        if (string.IsNullOrWhiteSpace(batchId)
            || batchId.Contains("..", StringComparison.Ordinal)
            || batchId.Contains('/')
            || batchId.Contains('\\')
            || batchId.Contains(':')
            || Path.IsPathRooted(batchId))
        {
            throw new ArgumentException($"Invalid batchId '{batchId}': path traversal or path separators are not allowed.", nameof(batchId));
        }
    }

    private static GradeDraftFile MergeDraftOnRefetch(GradeDraftFile existing, GradeDraftFile fresh)
    {
        var existingByRow = existing.Entries.ToDictionary(e => e.SheetRow);
        var mergedEntries = new List<GradeDraftEntry>(fresh.Entries.Count);

        foreach (var freshEntry in fresh.Entries)
        {
            if (existingByRow.TryGetValue(freshEntry.SheetRow, out var prev)
                && prev.FinalScore.HasValue
                && prev.WorkStatus == freshEntry.WorkStatus)
            {
                mergedEntries.Add(prev);
            }
            else
            {
                mergedEntries.Add(freshEntry);
            }
        }

        return new GradeDraftFile
        {
            BatchId = fresh.BatchId,
            UpdatedAt = DateTimeOffset.UtcNow,
            Entries = mergedEntries
        };
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return "file.bin";
        }

        var stem = Path.GetFileNameWithoutExtension(cleaned);
        if (ReservedDeviceNames.Contains(stem))
        {
            cleaned = "_" + cleaned;
        }

        return cleaned;
    }
}
