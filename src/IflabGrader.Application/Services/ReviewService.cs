using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using IflabGrader.Core.Rules;

namespace IflabGrader.Application.Services;

public sealed record ReviewedBatch(
    BatchManifest Manifest,
    GradeDraftFile Draft,
    DraftValidationResult Validation);

public sealed class ReviewService
{
    private readonly IGradingBatchRepository _batchRepo;
    private readonly AppSettings _settings;

    public ReviewService(IGradingBatchRepository batchRepo, AppSettings settings)
    {
        _batchRepo = batchRepo;
        _settings = settings;
    }

    public async Task<IReadOnlyList<ReviewedBatch>> ReviewAsync(
        string? batchId = null,
        bool allowNpmMismatch = false,
        CancellationToken ct = default)
    {
        var ids = string.IsNullOrWhiteSpace(batchId)
            ? await _batchRepo.ListBatchIdsAsync(ct)
            : [batchId];

        var results = new List<ReviewedBatch>();
        foreach (var id in ids)
        {
            var manifest = await _batchRepo.LoadBatchManifestAsync(id, ct);
            var draft = await _batchRepo.LoadGradeDraftAsync(id, ct);
            var validation = CoreGradeDraftValidator.Validate(manifest, draft, _settings.Grading, allowNpmMismatch);
            results.Add(new ReviewedBatch(manifest, draft, validation));
        }

        return results;
    }
}
