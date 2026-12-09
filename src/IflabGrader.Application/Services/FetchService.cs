using System.Globalization;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Application.Services;

public sealed record FetchedBatchSummary(
    string BatchId,
    string BatchDirectory,
    int PdfCount,
    int AutoZeroCount,
    int SyncOnlyCount,
    int MismatchCount);

public sealed record FetchReport(
    string AntigravityProjectPath,
    IReadOnlyList<FetchedBatchSummary> Batches,
    IReadOnlyList<string> Warnings);

public sealed class FetchService
{
    private readonly ScanService _scanService;
    private readonly IMoodleAssignmentRepository _assignRepo;
    private readonly IGradingBatchRepository _batchRepo;
    private readonly AppSettings _settings;
    private readonly ILogger<FetchService> _logger;

    public FetchService(
        ScanService scanService,
        IMoodleAssignmentRepository assignRepo,
        IGradingBatchRepository batchRepo,
        AppSettings settings,
        ILogger<FetchService> logger)
    {
        _scanService = scanService;
        _assignRepo = assignRepo;
        _batchRepo = batchRepo;
        _settings = settings;
        _logger = logger;
    }

    public async Task<FetchReport> FetchAsync(
        int? courseIdFilter = null,
        int? meetingFilter = null,
        CancellationToken ct = default,
        ScanScopeOverride? scopeOverride = null)
    {
        var scan = await _scanService.ScanAsync(courseIdFilter, meetingFilter, ct, scopeOverride);
        await _batchRepo.EnsureWorkspacePromptsAsync(ct);

        var fetched = new List<FetchedBatchSummary>();

        foreach (var batch in scan.Batches)
        {
            var actionable = batch.Students.Any(s =>
                s.Status is StudentWorkStatus.NeedsAiGrading or StudentWorkStatus.NeedsAutoZero or StudentWorkStatus.SyncToSheetOnly);

            if (!actionable)
            {
                continue;
            }

            var introAttachments = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var attUrl in batch.Assignment.IntroAttachmentUrls)
            {
                try
                {
                    var rawName = Uri.UnescapeDataString(Path.GetFileName(new Uri(attUrl).AbsolutePath));
                    if (string.IsNullOrWhiteSpace(rawName)) rawName = "attachment.bin";
                    var uniqueName = rawName;
                    var suffix = 2;
                    while (introAttachments.ContainsKey(uniqueName))
                    {
                        var stem = Path.GetFileNameWithoutExtension(rawName);
                        var ext = Path.GetExtension(rawName);
                        uniqueName = $"{stem}_{suffix++}{ext}";
                    }

                    introAttachments[uniqueName] = await _assignRepo.DownloadFileAsync(attUrl, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed downloading intro attachment/image '{Url}' for batch '{BatchId}'.", attUrl, batch.BatchId);
                }
            }

            var studentPdfs = new Dictionary<string, byte[]>();
            var referencePdfs = new Dictionary<string, byte[]>();
            var hasAiGrading = batch.Students.Any(s => s.Status == StudentWorkStatus.NeedsAiGrading);
            var manifestStudents = new List<BatchStudentManifest>();
            var draftEntries = new List<GradeDraftEntry>();

            foreach (var st in batch.Students)
            {
                string? pdfRelPath = null;
                if (st.Status == StudentWorkStatus.NeedsAiGrading &&
                    st.GradingTable is not null &&
                    st.GradingTable.SubmissionFiles.Count > 0)
                {
                    var file = st.GradingTable.SubmissionFiles[0];
                    var npmPrefix = st.Match.MoodleNpm ?? st.SheetRow.Npm;
                    var safeName = st.SheetRow.StudentName.Replace(" ", "_");
                    var ext = Path.GetExtension(file.FileName);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".pdf";
                    var localFileName = $"{npmPrefix}_{safeName}{ext}";

                    studentPdfs[localFileName] = await _assignRepo.DownloadFileAsync(file.DownloadUrl, ct);
                    pdfRelPath = $"submissions/{localFileName}";
                }
                else if (batch.Kind == AssignmentKind.LaporanAkhir &&
                         hasAiGrading &&
                         st.Status is StudentWorkStatus.AlreadyGraded or StudentWorkStatus.SyncToSheetOnly &&
                         st.GradingTable is not null &&
                         st.GradingTable.SubmissionFiles.Count > 0)
                {
                    var file = st.GradingTable.SubmissionFiles[0];
                    var npmPrefix = st.Match.MoodleNpm ?? st.SheetRow.Npm;
                    var safeName = st.SheetRow.StudentName.Replace(" ", "_");
                    var ext = Path.GetExtension(file.FileName);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".pdf";
                    var localFileName = $"{npmPrefix}_{safeName}{ext}";

                    referencePdfs[localFileName] = await _assignRepo.DownloadFileAsync(file.DownloadUrl, ct);
                    pdfRelPath = $"submissions/reference/{localFileName}";
                }

                manifestStudents.Add(new BatchStudentManifest(
                    UserId: st.Match.Participant?.UserId,
                    SheetNpm: st.SheetRow.Npm,
                    MoodleNpm: st.Match.MoodleNpm,
                    StudentName: st.SheetRow.StudentName,
                    SheetRow: st.SheetRow.RowNumber,
                    TargetCellA1: st.TargetCellA1,
                    TargetColumnIndex: st.TargetColumnIndex,
                    MatchStatus: st.Match.Status,
                    WorkStatus: st.Status,
                    Submitted: st.Match.Participant?.Submitted ?? false,
                    IsLate: st.GradingTable?.IsLate ?? false,
                    LateBy: st.GradingTable?.LateByText,
                    PdfRelativePath: pdfRelPath,
                    ExistingMoodleGrade: st.GradingTable?.ExistingGradeRaw,
                    MatchNote: st.Match.Note));

                var draftEntry = new GradeDraftEntry
                {
                    UserId = st.Match.Participant?.UserId,
                    SheetNpm = st.SheetRow.Npm,
                    MoodleNpm = st.Match.MoodleNpm,
                    StudentName = st.SheetRow.StudentName,
                    SheetRow = st.SheetRow.RowNumber,
                    TargetCellA1 = st.TargetCellA1,
                    TargetColumnIndex = st.TargetColumnIndex,
                    MatchStatus = st.Match.Status,
                    WorkStatus = st.Status,
                    IsLate = st.GradingTable?.IsLate ?? false
                };

                if (st.Status == StudentWorkStatus.NeedsAutoZero)
                {
                    draftEntry.AutoZero = true;
                    draftEntry.FinalScore = _settings.Grading.NonSubmissionScore;
                    draftEntry.Feedback = "Tidak mengumpulkan tugas.";
                    draftEntry.Reason = "Auto-zero setelah melewati batas waktu pengumpulan.";
                }
                else if (st.Status == StudentWorkStatus.SyncToSheetOnly &&
                         !string.IsNullOrWhiteSpace(st.GradingTable?.ExistingGradeRaw) &&
                         decimal.TryParse(st.GradingTable.ExistingGradeRaw.Replace(',', '.'), CultureInfo.InvariantCulture, out var existingNum))
                {
                    var normalized = existingNum > _settings.Grading.MaxScore && existingNum <= 100m
                        ? existingNum / 10m
                        : existingNum;
                    draftEntry.FinalScore = Math.Clamp((int)Math.Round(normalized), _settings.Grading.NonSubmissionScore, _settings.Grading.MaxScore);
                    draftEntry.Reason = "Sinkronisasi nilai dari Moodle ke spreadsheet.";
                }

                draftEntries.Add(draftEntry);
            }

            var manifest = new BatchManifest(
                BatchId: batch.BatchId,
                CreatedAt: DateTimeOffset.UtcNow,
                CourseId: batch.Course.Id,
                CourseFullName: batch.Course.FullName,
                CourseShortName: batch.Course.ShortName,
                Kelas: batch.Sheet.Kelas,
                MeetingNumber: batch.MeetingNumber,
                Kind: batch.Kind,
                CmId: batch.Assignment.CmId,
                AssignId: batch.Assignment.AssignId,
                ContextId: batch.Assignment.ContextId,
                AssignmentTitle: batch.Assignment.Title,
                SpreadsheetFileId: batch.Sheet.FileId,
                SpreadsheetUrl: batch.SpreadsheetEntry.Url,
                SpreadsheetTabName: batch.Sheet.TabName,
                SpreadsheetMimeType: batch.Sheet.MimeType,
                TargetSheetMeeting: batch.TargetSheetMeeting,
                TargetSheetSubColumn: batch.TargetSubColumn,
                LatePenaltyPoints: _settings.Grading.LatePenaltyPoints,
                MinScoreAfterPenalty: _settings.Grading.MinScoreAfterPenalty,
                PlagiarismScore: _settings.Grading.PlagiarismScore,
                NonSubmissionScore: _settings.Grading.NonSubmissionScore,
                Students: manifestStudents);

            var draft = new GradeDraftFile
            {
                BatchId = batch.BatchId,
                UpdatedAt = DateTimeOffset.UtcNow,
                Entries = draftEntries
            };

            var batchDir = await _batchRepo.SaveBatchAsync(
                manifest, draft, batch.Assignment.IntroMarkdown, introAttachments, studentPdfs, ct, referencePdfs);

            fetched.Add(new FetchedBatchSummary(
                batch.BatchId,
                batchDir,
                studentPdfs.Count,
                draftEntries.Count(e => e.AutoZero),
                draftEntries.Count(e => e.WorkStatus == StudentWorkStatus.SyncToSheetOnly),
                draftEntries.Count(e => e.MatchStatus is MatchStatus.NpmMismatchWarning or MatchStatus.NameMismatchWarning)));
        }

        var projectRoot = Path.Combine(_settings.Antigravity.WorkspaceRoot, _settings.Antigravity.ProjectName);
        _logger.LogInformation("Fetch completed: {Count} batches saved to {ProjectRoot}.", fetched.Count, projectRoot);
        return new FetchReport(projectRoot, fetched, scan.Warnings);
    }
}
