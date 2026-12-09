using IflabGrader.Application.Services;
using IflabGrader.Cli.Commands;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using IflabGrader.Core.Rules;
using Microsoft.Extensions.Logging.Abstractions;

namespace IflabGrader.Tests.Application;

public sealed class ApplicationServicesTests
{
    private sealed class FakeMoodleGradingRepo : IMoodleGradingRepository
    {
        public List<(int AssignId, int UserId, int Score)> Submitted { get; } = [];
        public Task<GradingPanelForm> GetGradingPanelFormAsync(int contextId, int userId, CancellationToken ct = default) =>
            Task.FromResult(new GradingPanelForm(contextId, userId, 10, false, new Dictionary<string, string>()));
        public Task SubmitGradeAsync(int assignId, int contextId, int userId, int score, string feedback, bool sendStudentNotifications, CancellationToken ct = default)
        {
            Submitted.Add((assignId, userId, score));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSheetRepo : ISpreadsheetRepository
    {
        public List<GradeCellUpdate> Updates { get; } = [];
        public Task<ParsedSheet> ReadSheetAsync(SpreadsheetEntry entry, string assistantName, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task UpdateGradeCellsAsync(SpreadsheetEntry entry, ParsedSheet sheet, IReadOnlyList<GradeCellUpdate> updates, CancellationToken ct = default)
        {
            Updates.AddRange(updates);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBatchRepo(BatchManifest manifest, GradeDraftFile draft) : IGradingBatchRepository
    {
        public Task EnsureWorkspacePromptsAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> SaveBatchAsync(BatchManifest m, GradeDraftFile d, string intro, IReadOnlyDictionary<string, byte[]> att, IReadOnlyDictionary<string, byte[]> pdfs, CancellationToken ct = default, IReadOnlyDictionary<string, byte[]>? referencePdfs = null) =>
            Task.FromResult("dir");
        public Task<IReadOnlyList<string>> ListBatchIdsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([manifest.BatchId]);
        public Task<BatchManifest> LoadBatchManifestAsync(string batchId, CancellationToken ct = default) => Task.FromResult(manifest);
        public Task<GradeDraftFile> LoadGradeDraftAsync(string batchId, CancellationToken ct = default) => Task.FromResult(draft);
        public Task SaveGradeDraftAsync(string batchId, GradeDraftFile updated, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> ArchiveBatchAsync(string batchId, CancellationToken ct = default) => Task.FromResult($"archive/{batchId}");
    }

    private sealed class FakeAuditRepo : IAuditLogRepository
    {
        public List<PushAuditEntry> Entries { get; } = [];
        public Task<bool> IsAlreadyPushedAsync(int assignId, int userId, CancellationToken ct = default, bool requireMoodle = true, bool requireSheet = true)
        {
            var m = Entries.Any(e => e.AssignId == assignId && e.UserId == userId && e.MoodlePushed);
            var s = Entries.Any(e => e.AssignId == assignId && e.UserId == userId && e.SheetPushed);
            return Task.FromResult((!requireMoodle || m) && (!requireSheet || s));
        }
        public Task AppendAsync(PushAuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void ScanClassify_Handles3IA19PrefilledZeroAndPartialSyncConflictsWithoutLoops()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var pastDue = now.AddDays(-1);
        var futureDue = now.AddDays(2);

        var pNoSub = new ParticipantInfo(1, "A", "1@t", "1", Submitted: false, RequireGrading: false);
        var matchNoSub = new StudentMatchResult(MatchStatus.Verified, pNoSub, "1", "1", null);

        // Pre-filled 0 in 3IA19, not graded in Moodle, past due -> NeedsAutoZero
        var ungradedRow = new GradingTableRow(1, null, HasMoodleGrade: false, false, null, []);
        Assert.Equal(StudentWorkStatus.NeedsAutoZero, ScanService.ClassifyStudentWork(matchNoSub, ungradedRow, "0", pastDue, now));

        // Same student after Moodle recorded 0 -> AlreadyGraded (no infinite loop)
        var gradedZeroRow = new GradingTableRow(1, "0", HasMoodleGrade: true, false, null, []);
        Assert.Equal(StudentWorkStatus.AlreadyGraded, ScanService.ClassifyStudentWork(matchNoSub, gradedZeroRow, "0", pastDue, now));

        // Future due date -> AwaitingDeadline (never premature 0)
        Assert.Equal(StudentWorkStatus.AwaitingDeadline, ScanService.ClassifyStudentWork(matchNoSub, ungradedRow, "", futureDue, now));

        // Moodle graded 8, sheet still 0 -> SyncToSheetOnly
        var gradedEightRow = new GradingTableRow(1, "8", HasMoodleGrade: true, false, null, []);
        Assert.Equal(StudentWorkStatus.SyncToSheetOnly, ScanService.ClassifyStudentWork(matchNoSub, gradedEightRow, "0", pastDue, now));

        // Sheet has 9, Moodle ungraded -> ConflictSheetOnly
        Assert.Equal(StudentWorkStatus.ConflictSheetOnly, ScanService.ClassifyStudentWork(matchNoSub, ungradedRow, "9", pastDue, now));
    }

    [Fact]
    public async Task PushService_DryRunWritesNothingAndApplyWritesBothAndIsIdempotent()
    {
        var manifest = new BatchManifest(
            "830_3IA20_P1_LA", DateTimeOffset.UtcNow, 830, "SBD 1", "SBD1", "3IA20",
            1, AssignmentKind.LaporanAkhir, 41553, 11744, 74387, "LA 1",
            "file1", "https://docs.google.com/spreadsheets/d/file1", "3IA20", "application/vnd.google-apps.spreadsheet",
            2, "LA", 1, 1, 1, 0, []);
        var draft = new GradeDraftFile
        {
            BatchId = "830_3IA20_P1_LA",
            Entries =
            [
                new GradeDraftEntry
                {
                    UserId = 4667, SheetNpm = "50424717", MoodleNpm = "50424717", StudentName = "Rifaldhi",
                    SheetRow = 34, TargetCellA1 = "L34", TargetColumnIndex = 11,
                    MatchStatus = MatchStatus.Verified, WorkStatus = StudentWorkStatus.NeedsAiGrading,
                    FinalScore = 9, Feedback = "Lengkap"
                }
            ]
        };

        var gradingRepo = new FakeMoodleGradingRepo();
        var sheetRepo = new FakeSheetRepo();
        var auditRepo = new FakeAuditRepo();
        var batchRepo = new FakeBatchRepo(manifest, draft);
        var svc = new PushService(batchRepo, gradingRepo, sheetRepo, auditRepo, new AppSettings(), NullLogger<PushService>.Instance);

        var dry = await svc.PushAsync(new PushOptions(Apply: false));
        Assert.True(dry.IsDryRun);
        Assert.Empty(gradingRepo.Submitted);
        Assert.Empty(sheetRepo.Updates);

        var applied = await svc.PushAsync(new PushOptions(Apply: true));
        Assert.False(applied.IsDryRun);
        Assert.Single(gradingRepo.Submitted);
        Assert.Single(sheetRepo.Updates);
        Assert.Contains(auditRepo.Entries, e => e.MoodlePushed && e.SheetPushed);
        var auditCountAfterApply = auditRepo.Entries.Count;

        var secondRun = await svc.PushAsync(new PushOptions(Apply: true));
        Assert.Single(gradingRepo.Submitted);
        Assert.Equal(auditCountAfterApply, auditRepo.Entries.Count);
        Assert.Contains("Skipped", secondRun.Items[0].Status);
    }

    [Fact]
    public void PushService_BuildCellNote_GeneratesConciseNotesOnlyForZeroAndOne()
    {
        var grading = new GradingSettings();

        var zeroNote = PushService.BuildCellNote(new GradeDraftEntry { FinalScore = 0, AutoZero = true, Reason = "Auto-zero setelah melewati batas waktu pengumpulan." }, grading);
        var plagNote = PushService.BuildCellNote(new GradeDraftEntry { FinalScore = 1, PlagiarismFlag = true, PlagiarismPeers = ["50424111"], Reason = "Query identik." }, grading);
        var lowNote = PushService.BuildCellNote(new GradeDraftEntry { FinalScore = 1, Feedback = "File kosong tanpa pengerjaan." }, grading);
        var normalNote = PushService.BuildCellNote(new GradeDraftEntry { FinalScore = 8, Feedback = "Bagus." }, grading);

        Assert.Equal("Tidak mengumpulkan tugas hingga batas waktu.", zeroNote);
        Assert.Contains("50424111", plagNote);
        Assert.Equal("File kosong tanpa pengerjaan.", lowNote);
        Assert.Null(normalNote);
    }

    [Fact]
    public void SmartCourseMatcher_PrioritizesAppsettingsCourseNameAndKelasOverFileTitle()
    {
        var courses = new List<CourseInfo>
        {
            new(830, "SBD 1 | 3IA20 | PTA 26/27", "SBD1-3IA20", "PTA"),
            new(999, "Jarkom | 3IA20 | PTA 26/27", "JK-3IA20", "PTA")
        };

        var matched = SmartCourseMatcher.MatchCourse(
            fileTitle: "Nilai Praktikum Tanpa Judul",
            tabName: "Nilai WEB",
            kelas: "",
            courses: courses,
            courseIdOverride: null,
            courseNameHint: "SBD 1 | 3IA20",
            kelasHint: "3IA20");

        Assert.NotNull(matched);
        Assert.Equal(830, matched!.Id);
    }

    [Fact]
    public void BackupCommand_ParsesMeetingsAndBuildsSafeBackupPrefix()
    {
        var single = BackupCommand.ParseMeetingList("2");
        var list = BackupCommand.ParseMeetingList("1, 3, 5");
        var range = BackupCommand.ParseMeetingList("2-4");
        var empty = BackupCommand.ParseMeetingList("");

        Assert.Equal([2], single.OrderBy(x => x));
        Assert.Equal([1, 3, 5], list.OrderBy(x => x));
        Assert.Equal([2, 3, 4], range.OrderBy(x => x));
        Assert.Empty(empty);

        Assert.Equal("backup_budi_santoso_", BackupCommand.BuildBackupPrefix("Budi Santoso"));
        Assert.Equal("backup_asisten_", BackupCommand.BuildBackupPrefix("   "));
    }
}
