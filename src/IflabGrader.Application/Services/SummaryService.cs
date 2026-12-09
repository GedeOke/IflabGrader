using System.Text;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;

namespace IflabGrader.Application.Services;

public sealed record SummaryStudentItem(
    string BatchId,
    string Kelas,
    string AssignmentTitle,
    int MeetingNumber,
    string TargetCellA1,
    string Npm,
    string StudentName,
    StudentWorkStatus WorkStatus,
    int? RawScore,
    int? FinalScore,
    bool AutoZero,
    bool IsLate,
    string? LateBy,
    bool PlagiarismFlag,
    IReadOnlyList<string> PlagiarismPeers,
    string Feedback,
    string Reason);

public sealed record SummaryReport(
    int BatchCount,
    int TotalStudents,
    IReadOnlyList<SummaryStudentItem> NonSubmitters,
    IReadOnlyList<SummaryStudentItem> LateSubmissions,
    IReadOnlyList<SummaryStudentItem> PlagiarismCases,
    IReadOnlyList<SummaryStudentItem> AllItems,
    string? SavedMarkdownPath);

public sealed class SummaryService
{
    private readonly IGradingBatchRepository _batchRepo;
    private readonly AppSettings _settings;

    public SummaryService(IGradingBatchRepository batchRepo, AppSettings settings)
    {
        _batchRepo = batchRepo;
        _settings = settings;
    }

    public async Task<SummaryReport> BuildSummaryAsync(
        string? batchId = null,
        IReadOnlyList<string>? batchIdsFilter = null,
        bool writeMarkdownFile = true,
        CancellationToken ct = default)
    {
        IReadOnlyList<string> ids;
        if (!string.IsNullOrWhiteSpace(batchId))
        {
            ids = [batchId];
        }
        else if (batchIdsFilter is { Count: > 0 })
        {
            ids = batchIdsFilter;
        }
        else
        {
            ids = await _batchRepo.ListBatchIdsAsync(ct);
        }

        var allItems = new List<SummaryStudentItem>();

        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var manifest = await _batchRepo.LoadBatchManifestAsync(id, ct);
            var draft = await _batchRepo.LoadGradeDraftAsync(id, ct);

            var manifestByRow = manifest.Students.ToDictionary(s => s.SheetRow);

            foreach (var entry in draft.Entries)
            {
                manifestByRow.TryGetValue(entry.SheetRow, out var mStudent);
                var lateBy = mStudent?.LateBy;

                allItems.Add(new SummaryStudentItem(
                    BatchId: manifest.BatchId,
                    Kelas: manifest.Kelas,
                    AssignmentTitle: manifest.AssignmentTitle,
                    MeetingNumber: manifest.MeetingNumber,
                    TargetCellA1: entry.TargetCellA1,
                    Npm: !string.IsNullOrWhiteSpace(entry.SheetNpm) ? entry.SheetNpm : (entry.MoodleNpm ?? "-"),
                    StudentName: entry.StudentName,
                    WorkStatus: entry.WorkStatus,
                    RawScore: entry.RawScore,
                    FinalScore: entry.FinalScore,
                    AutoZero: entry.AutoZero || entry.WorkStatus == StudentWorkStatus.NeedsAutoZero,
                    IsLate: entry.IsLate,
                    LateBy: lateBy,
                    PlagiarismFlag: entry.PlagiarismFlag,
                    PlagiarismPeers: entry.PlagiarismPeers ?? [],
                    Feedback: entry.Feedback ?? string.Empty,
                    Reason: entry.Reason ?? string.Empty));
            }
        }

        var nonSubmitters = allItems.Where(i => i.AutoZero).ToList();
        var lateSubmissions = allItems.Where(i => i.IsLate && !i.AutoZero).ToList();
        var plagiarismCases = allItems.Where(i => i.PlagiarismFlag).ToList();

        string? savedPath = null;
        if (writeMarkdownFile && ids.Count > 0)
        {
            var projectRoot = Path.Combine(_settings.Antigravity.WorkspaceRoot, _settings.Antigravity.ProjectName);
            Directory.CreateDirectory(projectRoot);
            savedPath = Path.Combine(projectRoot, "GRADING_SUMMARY.md");
            var draftReport = new SummaryReport(ids.Count, allItems.Count, nonSubmitters, lateSubmissions, plagiarismCases, allItems, savedPath);
            await File.WriteAllTextAsync(savedPath, BuildMarkdown(draftReport), ct);
        }

        return new SummaryReport(ids.Count, allItems.Count, nonSubmitters, lateSubmissions, plagiarismCases, allItems, savedPath);
    }

    public static string BuildMarkdown(SummaryReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Ringkasan Penilaian IFLab");
        sb.AppendLine();
        sb.AppendLine($"- Total Batch: {report.BatchCount}");
        sb.AppendLine($"- Total Entry Mahasiswa: {report.TotalStudents}");
        sb.AppendLine($"- Tidak Mengumpulkan (Nilai 0): {report.NonSubmitters.Count}");
        sb.AppendLine($"- Terlambat (Late): {report.LateSubmissions.Count}");
        sb.AppendLine($"- Terindikasi Plagiat: {report.PlagiarismCases.Count}");
        sb.AppendLine();

        sb.AppendLine("## 1. Tidak Mengumpulkan (Nilai 0)");
        if (report.NonSubmitters.Count == 0)
        {
            sb.AppendLine("Tidak ada.");
        }
        else
        {
            sb.AppendLine("| Batch | Kelas | NPM | Nama | Nilai | Alasan |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | :---: | :--- |");
            foreach (var item in report.NonSubmitters)
            {
                sb.AppendLine($"| {item.BatchId} | {item.Kelas} | {item.Npm} | {item.StudentName} | {item.FinalScore?.ToString() ?? "0"} | {CombineExplanation(item)} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 2. Pengumpulan Terlambat (Late)");
        if (report.LateSubmissions.Count == 0)
        {
            sb.AppendLine("Tidak ada.");
        }
        else
        {
            sb.AppendLine("| Batch | NPM | Nama | Durasi Telat | Raw -> Final | Alasan |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | :---: | :--- |");
            foreach (var item in report.LateSubmissions)
            {
                var scoreFlow = $"{item.RawScore?.ToString() ?? "-"} -> {item.FinalScore?.ToString() ?? "-"}";
                sb.AppendLine($"| {item.BatchId} | {item.Npm} | {item.StudentName} | {item.LateBy ?? "-"} | {scoreFlow} | {CombineExplanation(item)} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 3. Terindikasi Plagiat");
        if (report.PlagiarismCases.Count == 0)
        {
            sb.AppendLine("Tidak ada.");
        }
        else
        {
            sb.AppendLine("| Batch | NPM | Nama | Pasangan Plagiat | Final | Alasan |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | :---: | :--- |");
            foreach (var item in report.PlagiarismCases)
            {
                var peers = item.PlagiarismPeers.Count > 0 ? string.Join(", ", item.PlagiarismPeers) : "-";
                sb.AppendLine($"| {item.BatchId} | {item.Npm} | {item.StudentName} | {peers} | {item.FinalScore?.ToString() ?? "-"} | {CombineExplanation(item)} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 4. Rincian Semua Nilai & Alasan");
        sb.AppendLine("| Batch | NPM | Nama | Raw | Final | Telat | Plagiat | Alasan & Feedback |");
        sb.AppendLine("| :--- | :--- | :--- | :---: | :---: | :---: | :---: | :--- |");
        foreach (var item in report.AllItems)
        {
            var lateText = item.IsLate ? $"Ya ({item.LateBy ?? "-"})" : "Tidak";
            var plagText = item.PlagiarismFlag ? $"Ya ({string.Join(", ", item.PlagiarismPeers)})" : "Tidak";
            sb.AppendLine($"| {item.BatchId} | {item.Npm} | {item.StudentName} | {item.RawScore?.ToString() ?? "-"} | {item.FinalScore?.ToString() ?? "-"} | {lateText} | {plagText} | {CombineExplanation(item)} |");
        }

        return sb.ToString();
    }

    public static string CombineExplanation(SummaryStudentItem item)
    {
        var hasFeedback = !string.IsNullOrWhiteSpace(item.Feedback);
        var hasReason = !string.IsNullOrWhiteSpace(item.Reason);

        string combined;
        if (hasReason && hasFeedback && !string.Equals(item.Reason.Trim(), item.Feedback.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            combined = $"{item.Reason.Trim()} ; Feedback: {item.Feedback.Trim()}";
        }
        else if (hasReason)
        {
            combined = item.Reason.Trim();
        }
        else if (hasFeedback)
        {
            combined = item.Feedback.Trim();
        }
        else
        {
            return "-";
        }

        return combined
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("|", "/", StringComparison.Ordinal);
    }
}
