using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Application.Services;

public sealed record CleanBatchItem(
    string BatchId,
    bool IsFullyPushed,
    int ActionableEntries,
    int PushedEntries,
    string Action,
    string? ArchivePath);

public sealed record CleanReport(
    bool DryRun,
    bool IncludeAll,
    IReadOnlyList<CleanBatchItem> Items);

public sealed class CleanService
{
    private readonly IGradingBatchRepository _batchRepo;
    private readonly IAuditLogRepository _auditRepo;
    private readonly ILogger<CleanService> _logger;

    public CleanService(
        IGradingBatchRepository batchRepo,
        IAuditLogRepository auditRepo,
        ILogger<CleanService> logger)
    {
        _batchRepo = batchRepo;
        _auditRepo = auditRepo;
        _logger = logger;
    }

    public async Task<CleanReport> CleanAsync(
        bool dryRun = true,
        bool includeAll = false,
        CancellationToken ct = default)
    {
        var batchIds = await _batchRepo.ListBatchIdsAsync(ct);
        var items = new List<CleanBatchItem>();

        foreach (var batchId in batchIds)
        {
            ct.ThrowIfCancellationRequested();
            var manifest = await _batchRepo.LoadBatchManifestAsync(batchId, ct);
            var draft = await _batchRepo.LoadGradeDraftAsync(batchId, ct);

            var actionable = draft.Entries
                .Where(e => e.WorkStatus is StudentWorkStatus.NeedsAiGrading or StudentWorkStatus.NeedsAutoZero or StudentWorkStatus.SyncToSheetOnly)
                .ToList();

            var pushedCount = 0;
            foreach (var entry in actionable)
            {
                var requireMoodle = entry.WorkStatus != StudentWorkStatus.SyncToSheetOnly;
                if (entry.UserId.HasValue && await _auditRepo.IsAlreadyPushedAsync(manifest.AssignId, entry.UserId.Value, ct, requireMoodle: requireMoodle, requireSheet: true))
                {
                    pushedCount++;
                }
            }

            var isFullyPushed = actionable.Count > 0 && pushedCount == actionable.Count;
            var shouldArchive = includeAll || isFullyPushed;

            if (!shouldArchive)
            {
                items.Add(new CleanBatchItem(batchId, isFullyPushed, actionable.Count, pushedCount, "Skipped (belum push penuh)", null));
                continue;
            }

            if (dryRun)
            {
                items.Add(new CleanBatchItem(batchId, isFullyPushed, actionable.Count, pushedCount, "WouldArchive", null));
                continue;
            }

            var dest = await _batchRepo.ArchiveBatchAsync(batchId, ct);
            items.Add(new CleanBatchItem(batchId, isFullyPushed, actionable.Count, pushedCount, "Archived", dest));
        }

        _logger.LogInformation("Clean completed (DryRun={DryRun}, IncludeAll={IncludeAll}): {Total} batches inspected.",
            dryRun, includeAll, items.Count);
        return new CleanReport(dryRun, includeAll, items);
    }
}
