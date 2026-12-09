using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Rules;
using IflabGrader.Infrastructure.Workspace;
using Microsoft.Extensions.Logging.Abstractions;

namespace IflabGrader.Tests.Infrastructure;

public sealed class WorkspaceRepositoriesTests
{
    [Fact]
    public async Task SaveBatchAndPrompts_CreatesProjectRootRulesPromptManifestAndDraft()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var agy = new AntigravitySettings
            {
                ProjectName = "TestGradingProject",
                WorkspaceRoot = tempRoot,
                PromptInstructions = "Custom grading instruction from appsettings."
            };
            var grading = new GradingSettings { LatePenaltyPoints = 2, PlagiarismScore = 1 };

            var repo = new GradingBatchRepository(agy, grading, NullLogger<GradingBatchRepository>.Instance);
            var manifest = new BatchManifest(
                "830_SBD1_P1_LA", DateTimeOffset.UtcNow, 830, "SBD 1 | 3IA20", "SBD1", "3IA20",
                1, AssignmentKind.LaporanAkhir, 41553, 11744, 74387, "Laporan Akhir 1",
                "file1", "https://docs.google.com/spreadsheets/d/file1", "3IA20", "application/vnd.google-apps.spreadsheet",
                2, "LA", 2, 1, 1, 0, []);
            var draft = new GradeDraftFile { BatchId = "830_SBD1_P1_LA", Entries = [] };

            await repo.SaveBatchAsync(
                manifest,
                draft,
                "# Soal LA 1",
                new Dictionary<string, byte[]>(),
                new Dictionary<string, byte[]> { ["51424475_Rendy.pdf"] = [1, 2, 3] });

            var ruleFile = Path.Combine(tempRoot, "TestGradingProject", ".agent", "rules", "iflab-grading.md");
            var promptFile = Path.Combine(tempRoot, "TestGradingProject", "GRADING_PROMPT.md");
            Assert.True(File.Exists(ruleFile));
            Assert.True(File.Exists(promptFile));
            Assert.Contains("Custom grading instruction from appsettings.", await File.ReadAllTextAsync(ruleFile));
            Assert.Contains("2", await File.ReadAllTextAsync(promptFile));

            var loaded = await repo.LoadBatchManifestAsync("830_SBD1_P1_LA");
            Assert.Equal(830, loaded.CourseId);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void GradeDraftValidator_EnforcesRangePlagiarismAndNpmMismatchConfirmation()
    {
        var manifest = new BatchManifest(
            "b1", DateTimeOffset.UtcNow, 830, "SBD", "SBD", "3IA20",
            1, AssignmentKind.LaporanAkhir, 1, 2, 3, "LA 1",
            "f1", "url", "tab", "mime", 2, "LA", 1, 1, 1, 0, []);
        var settings = new GradingSettings();

        var draft = new GradeDraftFile
        {
            BatchId = "b1",
            Entries =
            [
                new GradeDraftEntry { UserId = 10, SheetNpm = "111", MoodleNpm = "222", StudentName = "A", MatchStatus = MatchStatus.NpmMismatchWarning, WorkStatus = StudentWorkStatus.NeedsAiGrading, FinalScore = 8 },
                new GradeDraftEntry { UserId = 11, SheetNpm = "333", MoodleNpm = "333", StudentName = "B", MatchStatus = MatchStatus.Verified, WorkStatus = StudentWorkStatus.NeedsAiGrading, PlagiarismFlag = true, FinalScore = 5 },
                new GradeDraftEntry { UserId = 12, SheetNpm = "444", MoodleNpm = "444", StudentName = "C", MatchStatus = MatchStatus.Verified, WorkStatus = StudentWorkStatus.NeedsAiGrading, FinalScore = 15 }
            ]
        };

        var res = CoreGradeDraftValidator.Validate(manifest, draft, settings, allowNpmMismatch: false);
        Assert.False(res.IsValid);
        Assert.Equal(3, res.Issues.Count);
    }

    [Fact]
    public void CoreGradeDraftValidator_DetectsTamperedUserIdOrTargetCellAgainstManifest()
    {
        var manifest = new BatchManifest(
            "b1", DateTimeOffset.UtcNow, 830, "SBD", "SBD", "3IA20",
            1, AssignmentKind.Activity, 1, 2, 3, "Act 1",
            "f1", "url", "tab", "mime", 1, "K", 1, 1, 1, 0,
            [new BatchStudentManifest(10, "111", "111", "A", 33, "I33", 8, MatchStatus.Verified, StudentWorkStatus.NeedsAiGrading, true, false, null, "submissions/111.pdf", null, null)]);

        var tamperedDraft = new GradeDraftFile
        {
            BatchId = "b1",
            Entries = [new GradeDraftEntry { UserId = 999, SheetNpm = "111", StudentName = "A", SheetRow = 33, TargetCellA1 = "I99", TargetColumnIndex = 8, MatchStatus = MatchStatus.Verified, WorkStatus = StudentWorkStatus.NeedsAiGrading, FinalScore = 10 }]
        };

        var res = CoreGradeDraftValidator.Validate(manifest, tamperedDraft, new GradingSettings(), allowNpmMismatch: true);
        Assert.False(res.IsValid);
        Assert.Contains(res.Issues, i => i.Message.Contains("modified", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GradingBatchRepository_RejectsPathTraversalAndSanitizesReservedNames()
    {
        Assert.Throws<ArgumentException>(() => GradingBatchRepository.ValidateBatchId("../escape"));
        Assert.Throws<ArgumentException>(() => GradingBatchRepository.ValidateBatchId("a\\b"));
        Assert.Equal("_CON.pdf", GradingBatchRepository.SanitizeFileName("CON.pdf"));
        Assert.Equal("file.bin", GradingBatchRepository.SanitizeFileName(".."));
    }

    [Fact]
    public async Task AuditLogRepository_SupportsSyncToSheetOnlyIdempotency()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_sync_audit_" + Guid.NewGuid().ToString("N"));
        try
        {
            var repo = new AuditLogRepository(new AntigravitySettings { WorkspaceRoot = tempRoot, ProjectName = "Proj" });
            await repo.AppendAsync(new PushAuditEntry(
                DateTimeOffset.UtcNow, "b1", 830, 11744, 4667, "50424717", "Rifaldhi", 9, "L34", MoodlePushed: false, SheetPushed: true));

            Assert.False(await repo.IsAlreadyPushedAsync(11744, 4667, requireMoodle: true, requireSheet: true));
            Assert.True(await repo.IsAlreadyPushedAsync(11744, 4667, requireMoodle: false, requireSheet: true));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AuditLogRepository_AppendsAndDetectsAlreadyPushed()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_audit_" + Guid.NewGuid().ToString("N"));
        try
        {
            var repo = new AuditLogRepository(new AntigravitySettings { WorkspaceRoot = tempRoot, ProjectName = "Proj" });
            Assert.False(await repo.IsAlreadyPushedAsync(11744, 4667));

            await repo.AppendAsync(new PushAuditEntry(
                DateTimeOffset.UtcNow, "b1", 830, 11744, 4667, "50424717", "Rifaldhi", 9, "L34", true, true));

            Assert.True(await repo.IsAlreadyPushedAsync(11744, 4667));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CleanService_ArchivesOnlyFullyPushedBatchesUnlessIncludeAll()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_clean_" + Guid.NewGuid().ToString("N"));
        try
        {
            var agy = new AntigravitySettings { ProjectName = "ProjClean", WorkspaceRoot = tempRoot };
            var batchRepo = new GradingBatchRepository(agy, new GradingSettings(), NullLogger<GradingBatchRepository>.Instance);
            var auditRepo = new AuditLogRepository(agy);
            var cleanSvc = new CleanService(batchRepo, auditRepo, NullLogger<CleanService>.Instance);

            var m1 = new BatchManifest(
                "B_PUSHED", DateTimeOffset.UtcNow, 830, "SBD", "SBD", "3IA20",
                1, AssignmentKind.Activity, 1, 1001, 3, "Act 1",
                "f1", "url", "tab", "mime", 1, "K", 1, 1, 1, 0, []);
            var d1 = new GradeDraftFile
            {
                BatchId = "B_PUSHED",
                Entries = [new GradeDraftEntry { UserId = 50, WorkStatus = StudentWorkStatus.NeedsAiGrading, FinalScore = 9 }]
            };
            await batchRepo.SaveBatchAsync(m1, d1, "", new Dictionary<string, byte[]>(), new Dictionary<string, byte[]>());
            await auditRepo.AppendAsync(new PushAuditEntry(DateTimeOffset.UtcNow, "B_PUSHED", 830, 1001, 50, "123", "A", 9, "I33", true, true));

            var m2 = m1 with { BatchId = "B_UNPUSHED", AssignId = 1002 };
            var d2 = new GradeDraftFile
            {
                BatchId = "B_UNPUSHED",
                Entries = [new GradeDraftEntry { UserId = 51, WorkStatus = StudentWorkStatus.NeedsAiGrading, FinalScore = 8 }]
            };
            await batchRepo.SaveBatchAsync(m2, d2, "", new Dictionary<string, byte[]>(), new Dictionary<string, byte[]>());

            var dryReport = await cleanSvc.CleanAsync(dryRun: true, includeAll: false);
            Assert.Equal("WouldArchive", dryReport.Items.Single(i => i.BatchId == "B_PUSHED").Action);
            Assert.StartsWith("Skipped", dryReport.Items.Single(i => i.BatchId == "B_UNPUSHED").Action);
            Assert.Equal(2, (await batchRepo.ListBatchIdsAsync()).Count);

            var applyReport = await cleanSvc.CleanAsync(dryRun: false, includeAll: false);
            Assert.Equal("Archived", applyReport.Items.Single(i => i.BatchId == "B_PUSHED").Action);
            Assert.Single(await batchRepo.ListBatchIdsAsync());
            Assert.True(Directory.Exists(Path.Combine(tempRoot, "ProjClean", "archive", "B_PUSHED")));

            var allReport = await cleanSvc.CleanAsync(dryRun: false, includeAll: true);
            Assert.Equal("Archived", allReport.Items.Single(i => i.BatchId == "B_UNPUSHED").Action);
            Assert.Empty(await batchRepo.ListBatchIdsAsync());
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SummaryService_CategorizesNonSubmittersLatePlagiarismAndWritesMarkdown()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_summary_" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings
            {
                Antigravity = new AntigravitySettings { ProjectName = "ProjSummary", WorkspaceRoot = tempRoot }
            };
            var batchRepo = new GradingBatchRepository(settings.Antigravity, settings.Grading, NullLogger<GradingBatchRepository>.Instance);
            var summarySvc = new SummaryService(batchRepo, settings);

            var manifest = new BatchManifest(
                "830_3IA20_P2_LA", DateTimeOffset.UtcNow, 830, "SBD 1 | 3IA20", "SBD1", "3IA20",
                2, AssignmentKind.LaporanAkhir, 1, 2, 3, "Laporan Akhir 2",
                "f1", "url", "tab", "mime", 3, "LA", 1, 1, 1, 0,
                [
                    new BatchStudentManifest(1, "101", "101", "Budi Bolos", 10, "M10", 13, MatchStatus.Verified, StudentWorkStatus.NeedsAutoZero, false, false, null, null, null, null),
                    new BatchStudentManifest(2, "102", "102", "Siti Telat", 11, "M11", 13, MatchStatus.Verified, StudentWorkStatus.NeedsAiGrading, true, true, "2 hours 15 mins late", "submissions/102.pdf", null, null),
                    new BatchStudentManifest(3, "103", "103", "Andi Plagiat", 12, "M12", 13, MatchStatus.Verified, StudentWorkStatus.NeedsAiGrading, true, false, null, "submissions/103.pdf", null, null)
                ]);

            var draft = new GradeDraftFile
            {
                BatchId = "830_3IA20_P2_LA",
                Entries =
                [
                    new GradeDraftEntry { UserId = 1, SheetNpm = "101", StudentName = "Budi Bolos", SheetRow = 10, TargetCellA1 = "M10", WorkStatus = StudentWorkStatus.NeedsAutoZero, AutoZero = true, FinalScore = 0, Reason = "Tidak mengumpulkan lewat deadline." },
                    new GradeDraftEntry { UserId = 2, SheetNpm = "102", StudentName = "Siti Telat", SheetRow = 11, TargetCellA1 = "M11", WorkStatus = StudentWorkStatus.NeedsAiGrading, IsLate = true, RawScore = 9, FinalScore = 8, Reason = "Query benar, dikurangi 1 poin karena terlambat.", Feedback = "Bagus, perhatikan deadline." },
                    new GradeDraftEntry { UserId = 3, SheetNpm = "103", StudentName = "Andi Plagiat", SheetRow = 12, TargetCellA1 = "M12", WorkStatus = StudentWorkStatus.NeedsAiGrading, PlagiarismFlag = true, PlagiarismPeers = ["104"], RawScore = 8, FinalScore = 1, Reason = "Query identik 100% dengan NPM 104." }
                ]
            };

            await batchRepo.SaveBatchAsync(manifest, draft, "", new Dictionary<string, byte[]>(), new Dictionary<string, byte[]>());

            var report = await summarySvc.BuildSummaryAsync(writeMarkdownFile: true);

            Assert.Equal(1, report.BatchCount);
            Assert.Equal(3, report.TotalStudents);
            Assert.Single(report.NonSubmitters);
            Assert.Equal("Budi Bolos", report.NonSubmitters[0].StudentName);
            Assert.Single(report.LateSubmissions);
            Assert.Equal("2 hours 15 mins late", report.LateSubmissions[0].LateBy);
            Assert.Single(report.PlagiarismCases);
            Assert.Equal(["104"], report.PlagiarismCases[0].PlagiarismPeers);
            Assert.NotNull(report.SavedMarkdownPath);
            Assert.True(File.Exists(report.SavedMarkdownPath));

            var md = await File.ReadAllTextAsync(report.SavedMarkdownPath!);
            Assert.Contains("Budi Bolos", md);
            Assert.Contains("2 hours 15 mins late", md);
            Assert.Contains("Query identik 100% dengan NPM 104.", md);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SaveBatchAndDraft_WritesReferencePdfsAndPersistsManualOverride()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_ref_" + Guid.NewGuid().ToString("N"));
        try
        {
            var agy = new AntigravitySettings { ProjectName = "ProjRef", WorkspaceRoot = tempRoot };
            var repo = new GradingBatchRepository(agy, new GradingSettings(), NullLogger<GradingBatchRepository>.Instance);
            var manifest = new BatchManifest(
                "841_3IA17_P3_LA", DateTimeOffset.UtcNow, 841, "KA | 3IA17", "KA", "3IA17",
                3, AssignmentKind.LaporanAkhir, 1, 2, 3, "LA 3",
                "f1", "url", "tab", "mime", 4, "LA", 1, 1, 1, 0, []);
            var draft = new GradeDraftFile
            {
                BatchId = "841_3IA17_P3_LA",
                Entries = [new GradeDraftEntry { UserId = 1, SheetNpm = "101", StudentName = "A", FinalScore = 7, Reason = "AI score" }]
            };

            var batchDir = await repo.SaveBatchAsync(
                manifest,
                draft,
                "# Soal",
                new Dictionary<string, byte[]>(),
                new Dictionary<string, byte[]> { ["101_A.pdf"] = [1, 2, 3] },
                CancellationToken.None,
                new Dictionary<string, byte[]> { ["102_Existing.pdf"] = [4, 5, 6] });

            Assert.True(File.Exists(Path.Combine(batchDir, "submissions", "reference", "102_Existing.pdf")));

            draft.Entries[0].FinalScore = 9;
            draft.Entries[0].Reason = "Manual override";
            await repo.SaveGradeDraftAsync("841_3IA17_P3_LA", draft);

            var reloaded = await repo.LoadGradeDraftAsync("841_3IA17_P3_LA");
            Assert.Equal(9, reloaded.Entries[0].FinalScore);
            Assert.Equal("Manual override", reloaded.Entries[0].Reason);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
