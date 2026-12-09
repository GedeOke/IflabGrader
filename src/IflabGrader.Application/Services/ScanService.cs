using System.Globalization;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using IflabGrader.Core.Rules;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Application.Services;

public sealed record ScannedStudentWork(
    StudentSheetRow SheetRow,
    StudentMatchResult Match,
    GradingTableRow? GradingTable,
    StudentWorkStatus Status,
    string TargetCellA1,
    int TargetColumnIndex,
    string CurrentSheetValue);

public sealed record ScannedBatch(
    string BatchId,
    SpreadsheetEntry SpreadsheetEntry,
    ParsedSheet Sheet,
    CourseInfo Course,
    AssignmentMetadata Assignment,
    AssignmentKind Kind,
    int MeetingNumber,
    int TargetSheetMeeting,
    string TargetSubColumn,
    int TargetColumnIndex,
    string TargetColumnA1,
    IReadOnlyList<ScannedStudentWork> Students);

public sealed record ScanScopeOverride(
    SpreadsheetEntry Spreadsheet,
    string AssistantName,
    IReadOnlySet<int>? MeetingNumbers = null,
    string? BatchIdPrefix = null);

public sealed record ScanReport(
    IReadOnlyList<ScannedBatch> Batches,
    IReadOnlyList<string> Warnings);

public sealed class ScanService
{
    private readonly IMoodleCourseRepository _courseRepo;
    private readonly IMoodleAssignmentRepository _assignRepo;
    private readonly ISpreadsheetRepository _sheetRepo;
    private readonly AppSettings _settings;
    private readonly ILogger<ScanService> _logger;
    private readonly Func<DateTimeOffset> _clock;

    public ScanService(
        IMoodleCourseRepository courseRepo,
        IMoodleAssignmentRepository assignRepo,
        ISpreadsheetRepository sheetRepo,
        AppSettings settings,
        ILogger<ScanService> logger,
        Func<DateTimeOffset>? clock = null)
    {
        _courseRepo = courseRepo;
        _assignRepo = assignRepo;
        _sheetRepo = sheetRepo;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public async Task<ScanReport> ScanAsync(
        int? courseIdFilter = null,
        int? meetingFilter = null,
        CancellationToken ct = default,
        ScanScopeOverride? scopeOverride = null)
    {
        var batches = new List<ScannedBatch>();
        var warnings = new List<string>();
        var now = _clock();

        var courses = await _courseRepo.GetEnrolledCoursesAsync(ct);
        var targetSpreadsheets = scopeOverride is not null
            ? new List<SpreadsheetEntry> { scopeOverride.Spreadsheet }
            : _settings.Spreadsheets;
        var targetAssistant = scopeOverride is not null
            ? scopeOverride.AssistantName
            : _settings.Assistant.Name;

        foreach (var entry in targetSpreadsheets)
        {
            ParsedSheet sheet;
            try
            {
                sheet = await _sheetRepo.ReadSheetAsync(entry, targetAssistant, ct);
            }
            catch (Exception ex)
            {
                var msg = $"Failed reading spreadsheet '{entry.Url}': {ex.Message}";
                _logger.LogWarning(ex, "Failed reading spreadsheet {Url}", entry.Url);
                warnings.Add(msg);
                continue;
            }

            if (sheet.AssistantStudents.Count == 0)
            {
                warnings.Add($"Spreadsheet '{sheet.FileTitle}/{sheet.TabName}' has 0 students under assistant '{targetAssistant}'.");
                continue;
            }

            var course = SmartCourseMatcher.MatchCourse(
                sheet.FileTitle, sheet.TabName, sheet.Kelas, courses, entry.CourseIdOverride, entry.CourseName, entry.Kelas);

            if (course is null)
            {
                warnings.Add($"Could not auto-match spreadsheet '{sheet.FileTitle}/{sheet.TabName}' (kelas '{sheet.Kelas}') to any Moodle course. Set CourseIdOverride in appsettings.json.");
                continue;
            }

            if (courseIdFilter.HasValue && course.Id != courseIdFilter.Value)
            {
                continue;
            }

            var state = await _courseRepo.GetCourseStateAsync(course.Id, ct);
            var finalMeeting = FinalMeetingDetector.DetectFinalMeeting(state.Sections, entry.TotalMeetingsOverride);

            var assignModules = state.Modules
                .Where(m => m.Visible && string.Equals(m.ModuleType, "assign", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var mod in assignModules)
            {
                var kind = ModuleClassifier.Classify(mod.Name);
                if (!kind.HasValue) continue;
                if (meetingFilter.HasValue && mod.SectionNumber != meetingFilter.Value) continue;
                if (scopeOverride?.MeetingNumbers is { Count: > 0 } allowedMeetings && !allowedMeetings.Contains(mod.SectionNumber)) continue;

                var targetCol = CyclicLaShiftRule.GetTargetColumn(kind.Value, mod.SectionNumber, finalMeeting);
                var cellKey = CyclicLaShiftRule.BuildCellKey(targetCol.SheetMeetingNumber, targetCol.SubColumn);

                if (!sheet.ColumnIndexes.TryGetValue(cellKey, out var colIndex))
                {
                    warnings.Add($"Course {course.Id} '{mod.Name}' maps to sheet column '{cellKey}', which does not exist in '{sheet.FileTitle}/{sheet.TabName}' (finalMeeting={finalMeeting?.ToString() ?? "unfinalized"}). Skipped.");
                    continue;
                }

                var colLetter = ColumnIndexToLetter(colIndex);
                var meta = await _assignRepo.GetAssignmentMetadataAsync(mod.CmId, ct);
                var participants = await _assignRepo.GetParticipantsAsync(meta.AssignId, ct);
                var tableRows = await _assignRepo.GetGradingTableSnapshotAsync(mod.CmId, ct);

                var scannedStudents = new List<ScannedStudentWork>();
                foreach (var sRow in sheet.AssistantStudents)
                {
                    var match = DualKeyStudentMatcher.Match(sRow, participants);
                    var currentVal = sRow.GradeCells.TryGetValue(cellKey, out var v) ? v.Trim() : string.Empty;
                    GradingTableRow? gtRow = match.Participant is not null && tableRows.TryGetValue(match.Participant.UserId, out var gr)
                        ? gr
                        : null;

                    var status = ClassifyStudentWork(match, gtRow, currentVal, meta.DueDate, now);
                    scannedStudents.Add(new ScannedStudentWork(
                        sRow,
                        match,
                        gtRow,
                        status,
                        $"{colLetter}{sRow.RowNumber}",
                        colIndex,
                        currentVal));
                }

                var shortTag = kind.Value == AssignmentKind.LaporanAkhir ? "LA" : "K";
                var kelasSlug = string.IsNullOrWhiteSpace(sheet.Kelas) ? "CLASS" : sheet.Kelas.Replace(" ", "");
                var prefix = string.IsNullOrWhiteSpace(scopeOverride?.BatchIdPrefix) ? string.Empty : scopeOverride!.BatchIdPrefix;
                var batchId = $"{prefix}{course.Id}_{kelasSlug}_P{mod.SectionNumber}_{shortTag}";

                batches.Add(new ScannedBatch(
                    batchId,
                    entry,
                    sheet,
                    course,
                    meta,
                    kind.Value,
                    mod.SectionNumber,
                    targetCol.SheetMeetingNumber,
                    targetCol.SubColumn,
                    colIndex,
                    colLetter,
                    scannedStudents));
            }
        }

        _logger.LogInformation("Scan completed: {BatchCount} batches, {WarningCount} warnings.", batches.Count, warnings.Count);
        return new ScanReport(batches, warnings);
    }

    public static StudentWorkStatus ClassifyStudentWork(
        StudentMatchResult match,
        GradingTableRow? gradingTable,
        string currentSheetValue,
        DateTimeOffset? dueDate,
        DateTimeOffset now)
    {
        if (match.Status == MatchStatus.Unmatched || match.Participant is null)
        {
            return StudentWorkStatus.UnmatchedStudent;
        }

        var hasMoodleGrade = gradingTable?.HasMoodleGrade ?? (!match.Participant.RequireGrading && match.Participant.Submitted);
        var sheetIsEmpty = string.IsNullOrWhiteSpace(currentSheetValue);
        var sheetIsZero = string.Equals(currentSheetValue, "0", StringComparison.Ordinal);

        if (hasMoodleGrade)
        {
            var moodleGradeNum = ParseDecimalOrZero(gradingTable?.ExistingGradeRaw);
            if (sheetIsEmpty || (sheetIsZero && moodleGradeNum > 0))
            {
                return StudentWorkStatus.SyncToSheetOnly;
            }

            return StudentWorkStatus.AlreadyGraded;
        }

        if (!sheetIsEmpty && !sheetIsZero)
        {
            return StudentWorkStatus.ConflictSheetOnly;
        }

        if (match.Participant.Submitted)
        {
            return StudentWorkStatus.NeedsAiGrading;
        }

        if (dueDate.HasValue && dueDate.Value < now)
        {
            return StudentWorkStatus.NeedsAutoZero;
        }

        return StudentWorkStatus.AwaitingDeadline;
    }

    private static decimal ParseDecimalOrZero(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        decimal.TryParse(raw.Replace(',', '.'), CultureInfo.InvariantCulture, out var d)
            ? d
            : 0m;

    private static string ColumnIndexToLetter(int zeroBasedIndex)
    {
        var dividend = zeroBasedIndex + 1;
        var name = string.Empty;
        while (dividend > 0)
        {
            var modulo = (dividend - 1) % 26;
            name = Convert.ToChar('A' + modulo) + name;
            dividend = (dividend - modulo) / 26;
        }

        return name;
    }
}
