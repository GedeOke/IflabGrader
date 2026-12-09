namespace IflabGrader.Core.Domain;

public enum AssignmentKind
{
    Activity,
    LaporanAkhir
}

public enum MatchStatus
{
    Verified,
    NpmMismatchWarning,
    NameMismatchWarning,
    Unmatched
}

public enum StudentWorkStatus
{
    NeedsAiGrading,
    NeedsAutoZero,
    AwaitingDeadline,
    SyncToSheetOnly,
    ConflictSheetOnly,
    AlreadyGraded,
    UnmatchedStudent
}

public sealed record CourseInfo(
    int Id,
    string FullName,
    string ShortName,
    string Category);

public sealed record CourseSection(
    int Id,
    int Number,
    string Title,
    bool Visible);

public sealed record CourseModule(
    int CmId,
    string ModuleType,
    int SectionNumber,
    string Name,
    string Url,
    bool Visible);

public sealed record CourseState(
    int CourseId,
    IReadOnlyList<CourseSection> Sections,
    IReadOnlyList<CourseModule> Modules);

public sealed record AssignmentMetadata(
    int CmId,
    int AssignId,
    int ContextId,
    string Title,
    string IntroMarkdown,
    IReadOnlyList<string> IntroAttachmentUrls,
    DateTimeOffset? DueDate);

public sealed record ParticipantInfo(
    int UserId,
    string FullName,
    string Email,
    string Npm,
    bool Submitted,
    bool RequireGrading);

public sealed record GradingTableRow(
    int UserId,
    string? ExistingGradeRaw,
    bool HasMoodleGrade,
    bool IsLate,
    string? LateByText,
    IReadOnlyList<SubmissionFileLink> SubmissionFiles);

public sealed record SubmissionFileLink(
    string FileName,
    string DownloadUrl);

public sealed record GradingPanelForm(
    int ContextId,
    int UserId,
    decimal? MaxGrade,
    bool HasRubric,
    Dictionary<string, string> FormFields);

public sealed record SheetColumnTarget(
    int SheetMeetingNumber,
    string SubColumn);

public sealed record StudentSheetRow(
    int RowNumber,
    int No,
    string AssistantName,
    string StudentName,
    string Kelas,
    string Npm,
    IReadOnlyDictionary<string, string> GradeCells);

public sealed record ParsedSheet(
    string FileId,
    string FileTitle,
    string TabName,
    string MimeType,
    string Kelas,
    int MaxMeetingColumns,
    IReadOnlyDictionary<string, int> ColumnIndexes,
    IReadOnlyList<StudentSheetRow> AssistantStudents);

public sealed record StudentMatchResult(
    MatchStatus Status,
    ParticipantInfo? Participant,
    string SheetNpm,
    string? MoodleNpm,
    string? Note);

public sealed record GradeCellUpdate(
    int RowNumber,
    int ColumnIndex,
    string ColumnA1,
    string Value,
    string? Note = null);

public sealed record BatchStudentManifest(
    int? UserId,
    string SheetNpm,
    string? MoodleNpm,
    string StudentName,
    int SheetRow,
    string TargetCellA1,
    int TargetColumnIndex,
    MatchStatus MatchStatus,
    StudentWorkStatus WorkStatus,
    bool Submitted,
    bool IsLate,
    string? LateBy,
    string? PdfRelativePath,
    string? ExistingMoodleGrade,
    string? MatchNote);

public sealed record BatchManifest(
    string BatchId,
    DateTimeOffset CreatedAt,
    int CourseId,
    string CourseFullName,
    string CourseShortName,
    string Kelas,
    int MeetingNumber,
    AssignmentKind Kind,
    int CmId,
    int AssignId,
    int ContextId,
    string AssignmentTitle,
    string SpreadsheetFileId,
    string SpreadsheetUrl,
    string SpreadsheetTabName,
    string SpreadsheetMimeType,
    int TargetSheetMeeting,
    string TargetSheetSubColumn,
    int LatePenaltyPoints,
    int MinScoreAfterPenalty,
    int PlagiarismScore,
    int NonSubmissionScore,
    IReadOnlyList<BatchStudentManifest> Students);

public sealed class GradeDraftEntry
{
    public int? UserId { get; set; }
    public string SheetNpm { get; set; } = string.Empty;
    public string? MoodleNpm { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public int SheetRow { get; set; }
    public string TargetCellA1 { get; set; } = string.Empty;
    public int TargetColumnIndex { get; set; }
    public MatchStatus MatchStatus { get; set; }
    public StudentWorkStatus WorkStatus { get; set; }
    public bool AutoZero { get; set; }
    public bool MismatchConfirmed { get; set; }
    public bool IsLate { get; set; }
    public int? RawScore { get; set; }
    public int? FinalScore { get; set; }
    public bool PlagiarismFlag { get; set; }
    public List<string> PlagiarismPeers { get; set; } = [];
    public string Feedback { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public bool NeedsManualReview { get; set; }
}

public sealed class GradeDraftFile
{
    public string BatchId { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<GradeDraftEntry> Entries { get; set; } = [];
}

public sealed record PushAuditEntry(
    DateTimeOffset Timestamp,
    string BatchId,
    int CourseId,
    int AssignId,
    int UserId,
    string Npm,
    string StudentName,
    int Score,
    string TargetCellA1,
    bool MoodlePushed,
    bool SheetPushed);

public sealed record ValidationIssue(
    string StudentNpm,
    string StudentName,
    string Message,
    bool IsBlocking);

public sealed record DraftValidationResult(
    bool IsValid,
    IReadOnlyList<ValidationIssue> Issues);
