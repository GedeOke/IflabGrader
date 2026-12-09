using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Repositories;

public interface IMoodleCourseRepository
{
    Task<IReadOnlyList<CourseInfo>> GetEnrolledCoursesAsync(CancellationToken ct = default);
    Task<CourseState> GetCourseStateAsync(int courseId, CancellationToken ct = default);
}

public interface IMoodleAssignmentRepository
{
    Task<AssignmentMetadata> GetAssignmentMetadataAsync(int cmId, CancellationToken ct = default);
    Task<IReadOnlyList<ParticipantInfo>> GetParticipantsAsync(int assignId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<int, GradingTableRow>> GetGradingTableSnapshotAsync(int cmId, CancellationToken ct = default);
    Task<byte[]> DownloadFileAsync(string url, CancellationToken ct = default);
}

public interface IMoodleGradingRepository
{
    Task<GradingPanelForm> GetGradingPanelFormAsync(int contextId, int userId, CancellationToken ct = default);
    Task SubmitGradeAsync(
        int assignId,
        int contextId,
        int userId,
        int score,
        string feedback,
        bool sendStudentNotifications,
        CancellationToken ct = default);
}

public interface ISpreadsheetRepository
{
    Task<ParsedSheet> ReadSheetAsync(SpreadsheetEntry entry, string assistantName, CancellationToken ct = default);
    Task UpdateGradeCellsAsync(
        SpreadsheetEntry entry,
        ParsedSheet sheet,
        IReadOnlyList<GradeCellUpdate> updates,
        CancellationToken ct = default);
}

public interface IGradingBatchRepository
{
    Task EnsureWorkspacePromptsAsync(CancellationToken ct = default);
    Task<string> SaveBatchAsync(
        BatchManifest manifest,
        GradeDraftFile draft,
        string introMarkdown,
        IReadOnlyDictionary<string, byte[]> introAttachments,
        IReadOnlyDictionary<string, byte[]> studentPdfs,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, byte[]>? referencePdfs = null);
    Task<IReadOnlyList<string>> ListBatchIdsAsync(CancellationToken ct = default);
    Task<BatchManifest> LoadBatchManifestAsync(string batchId, CancellationToken ct = default);
    Task<GradeDraftFile> LoadGradeDraftAsync(string batchId, CancellationToken ct = default);
    Task SaveGradeDraftAsync(string batchId, GradeDraftFile draft, CancellationToken ct = default);
    Task<string> ArchiveBatchAsync(string batchId, CancellationToken ct = default);
}

public interface IAuditLogRepository
{
    Task<bool> IsAlreadyPushedAsync(
        int assignId,
        int userId,
        CancellationToken ct = default,
        bool requireMoodle = true,
        bool requireSheet = true);
    Task AppendAsync(PushAuditEntry entry, CancellationToken ct = default);
}

public sealed record AntigravityBatchProgress(
    string BatchId,
    int CompletedCount,
    int ActiveCount,
    int TotalCount,
    int FailedCount,
    string Status);

public sealed record AntigravityRunResult(
    bool ExecutedAutomatically,
    string ModeUsed,
    string? ConversationId,
    string Message);

public interface IAntigravityRunner
{
    Task<AntigravityRunResult> RunGradingAsync(
        string projectRoot,
        IReadOnlyList<string> batchIds,
        CancellationToken ct = default,
        Action<AntigravityBatchProgress>? onProgress = null);
}
