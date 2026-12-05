using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Infrastructure.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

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

        var res = GradeDraftValidator.Validate(manifest, draft, settings, allowNpmMismatch: false);
        Assert.False(res.IsValid);
        Assert.Equal(3, res.Issues.Count);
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
    public async Task SaveBatchAsync_ExtractsPdfTextSidecarForReadablePdfAndSkipsInvalidBytes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_pdf_" + Guid.NewGuid().ToString("N"));
        try
        {
            var builder = new PdfDocumentBuilder();
            var page = builder.AddPage(PageSize.A4);
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            page.AddText("Laporan Akhir Praktikum Basis Data Query SELECT FROM mahasiswa", 12, new PdfPoint(25, 700), font);
            var validPdfBytes = builder.Build();

            var extracted = PdfTextExtractor.TryExtractText(validPdfBytes);
            Assert.NotNull(extracted);
            Assert.Contains("SELECT FROM mahasiswa", extracted);
            Assert.Null(PdfTextExtractor.TryExtractText([1, 2, 3]));

            var agy = new AntigravitySettings { ProjectName = "ProjPdf", WorkspaceRoot = tempRoot };
            var repo = new GradingBatchRepository(agy, new GradingSettings(), NullLogger<GradingBatchRepository>.Instance);
            var manifest = new BatchManifest(
                "830_P1_LA", DateTimeOffset.UtcNow, 830, "SBD", "SBD", "3IA20",
                1, AssignmentKind.LaporanAkhir, 1, 2, 3, "LA 1",
                "f1", "url", "tab", "mime", 2, "LA", 1, 1, 1, 0, []);
            var draft = new GradeDraftFile { BatchId = "830_P1_LA", Entries = [] };

            var batchDir = await repo.SaveBatchAsync(
                manifest,
                draft,
                "# Soal",
                new Dictionary<string, byte[]>(),
                new Dictionary<string, byte[]>
                {
                    ["50424717_Valid.pdf"] = validPdfBytes,
                    ["50424718_Scan.pdf"] = [1, 2, 3]
                });

            Assert.True(File.Exists(Path.Combine(batchDir, "submissions", "50424717_Valid.txt")));
            Assert.False(File.Exists(Path.Combine(batchDir, "submissions", "50424718_Scan.txt")));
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
}
