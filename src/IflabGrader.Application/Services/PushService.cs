using System.Globalization;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using IflabGrader.Core.Rules;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Application.Services;

public sealed record PushOptions(
    string? BatchId = null,
    bool Apply = false,
    bool MoodleOnly = false,
    bool SheetsOnly = false,
    bool AllowNpmMismatch = false,
    bool Force = false);

public sealed record PushItemOutcome(
    string BatchId,
    string Npm,
    string StudentName,
    int Score,
    string TargetCellA1,
    bool MoodleUpdated,
    bool SheetUpdated,
    string Status);

public sealed record PushReport(
    bool IsDryRun,
    IReadOnlyList<PushItemOutcome> Items,
    IReadOnlyList<ValidationIssue> BlockingIssues);

public sealed class PushService
{
    private readonly IGradingBatchRepository _batchRepo;
    private readonly IMoodleGradingRepository _gradingRepo;
    private readonly ISpreadsheetRepository _sheetRepo;
    private readonly IAuditLogRepository _auditRepo;
    private readonly AppSettings _settings;
    private readonly ILogger<PushService> _logger;

    public PushService(
        IGradingBatchRepository batchRepo,
        IMoodleGradingRepository gradingRepo,
        ISpreadsheetRepository sheetRepo,
        IAuditLogRepository auditRepo,
        AppSettings settings,
        ILogger<PushService> logger)
    {
        _batchRepo = batchRepo;
        _gradingRepo = gradingRepo;
        _sheetRepo = sheetRepo;
        _auditRepo = auditRepo;
        _settings = settings;
        _logger = logger;
    }

    public async Task<PushReport> PushAsync(PushOptions options, CancellationToken ct = default)
    {
        var ids = string.IsNullOrWhiteSpace(options.BatchId)
            ? await _batchRepo.ListBatchIdsAsync(ct)
            : [options.BatchId];

        var outcomes = new List<PushItemOutcome>();
        var allBlocking = new List<ValidationIssue>();

        foreach (var id in ids)
        {
            var manifest = await _batchRepo.LoadBatchManifestAsync(id, ct);
            var draft = await _batchRepo.LoadGradeDraftAsync(id, ct);
            var validation = CoreGradeDraftValidator.Validate(manifest, draft, _settings.Grading, options.AllowNpmMismatch);

            if (!validation.IsValid)
            {
                allBlocking.AddRange(validation.Issues.Where(i => i.IsBlocking));
                continue;
            }

            var sheetUpdates = new List<GradeCellUpdate>();
            var pendingAudits = new List<(GradeDraftEntry Entry, bool MoodleOk)>();

            foreach (var entry in draft.Entries)
            {
                if (entry.WorkStatus is StudentWorkStatus.AlreadyGraded or StudentWorkStatus.AwaitingDeadline)
                {
                    continue;
                }

                if (!entry.UserId.HasValue || !entry.FinalScore.HasValue)
                {
                    continue;
                }

                var shouldPushMoodle = !options.SheetsOnly && entry.WorkStatus != StudentWorkStatus.SyncToSheetOnly;
                var shouldPushSheet = !options.MoodleOnly;

                var alreadyPushed = !options.Force && await _auditRepo.IsAlreadyPushedAsync(
                    manifest.AssignId,
                    entry.UserId.Value,
                    ct,
                    requireMoodle: shouldPushMoodle,
                    requireSheet: shouldPushSheet);
                if (alreadyPushed)
                {
                    outcomes.Add(new PushItemOutcome(
                        id, entry.SheetNpm, entry.StudentName, entry.FinalScore.Value, entry.TargetCellA1,
                        false, false, "Skipped (already pushed)"));
                    continue;
                }

                if (!options.Apply)
                {
                    outcomes.Add(new PushItemOutcome(
                        id, entry.SheetNpm, entry.StudentName, entry.FinalScore.Value, entry.TargetCellA1,
                        shouldPushMoodle, shouldPushSheet, "Dry-run (planned)"));
                    continue;
                }

                var moodleDone = false;
                if (shouldPushMoodle)
                {
                    var alreadyMoodle = !options.Force && await _auditRepo.IsAlreadyPushedAsync(
                        manifest.AssignId, entry.UserId.Value, ct, requireMoodle: true, requireSheet: false);
                    if (!alreadyMoodle)
                    {
                        await _gradingRepo.SubmitGradeAsync(
                            manifest.AssignId,
                            manifest.ContextId,
                            entry.UserId.Value,
                            entry.FinalScore.Value,
                            entry.Feedback ?? string.Empty,
                            _settings.Grading.SendStudentNotifications,
                            ct);
                        await _auditRepo.AppendAsync(new PushAuditEntry(
                            DateTimeOffset.UtcNow,
                            id,
                            manifest.CourseId,
                            manifest.AssignId,
                            entry.UserId.Value,
                            entry.SheetNpm,
                            entry.StudentName,
                            entry.FinalScore.Value,
                            entry.TargetCellA1,
                            MoodlePushed: true,
                            SheetPushed: false), ct);
                    }

                    moodleDone = true;
                }

                if (shouldPushSheet)
                {
                    var colLetter = new string(entry.TargetCellA1.TakeWhile(char.IsLetter).ToArray());
                    sheetUpdates.Add(new GradeCellUpdate(
                        entry.SheetRow,
                        entry.TargetColumnIndex,
                        colLetter,
                        entry.FinalScore.Value.ToString(CultureInfo.InvariantCulture)));
                }

                pendingAudits.Add((entry, moodleDone));
            }

            if (options.Apply && pendingAudits.Count > 0)
            {
                var sheetDone = false;
                if (!options.MoodleOnly && sheetUpdates.Count > 0)
                {
                    var ssEntry = new SpreadsheetEntry
                    {
                        Url = manifest.SpreadsheetUrl,
                        TabName = manifest.SpreadsheetTabName
                    };
                    var stubSheet = new ParsedSheet(
                        manifest.SpreadsheetFileId,
                        manifest.CourseFullName,
                        manifest.SpreadsheetTabName,
                        manifest.SpreadsheetMimeType,
                        manifest.Kelas,
                        0,
                        new Dictionary<string, int>(),
                        []);

                    await _sheetRepo.UpdateGradeCellsAsync(ssEntry, stubSheet, sheetUpdates, ct);
                    sheetDone = true;
                }

                foreach (var (entry, moodleDone) in pendingAudits)
                {
                    if (sheetDone)
                    {
                        await _auditRepo.AppendAsync(new PushAuditEntry(
                            DateTimeOffset.UtcNow,
                            id,
                            manifest.CourseId,
                            manifest.AssignId,
                            entry.UserId!.Value,
                            entry.SheetNpm,
                            entry.StudentName,
                            entry.FinalScore!.Value,
                            entry.TargetCellA1,
                            moodleDone,
                            SheetPushed: true), ct);
                    }

                    outcomes.Add(new PushItemOutcome(
                        id, entry.SheetNpm, entry.StudentName, entry.FinalScore!.Value, entry.TargetCellA1,
                        moodleDone, sheetDone, "Pushed"));
                }
            }
        }

        _logger.LogInformation("Push finished (dryRun={DryRun}): {ItemCount} items, {IssueCount} blocking issues.",
            !options.Apply, outcomes.Count, allBlocking.Count);

        return new PushReport(!options.Apply, outcomes, allBlocking);
    }
}
