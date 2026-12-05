using System.Text.Json;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using IflabGrader.Core.Rules;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleAssignmentRepository : IMoodleAssignmentRepository
{
    private readonly MoodleSessionManager _session;
    private readonly MoodleRpcClient _rpc;
    private readonly ILogger<MoodleAssignmentRepository> _logger;

    public MoodleAssignmentRepository(
        MoodleSessionManager session,
        MoodleRpcClient rpc,
        ILogger<MoodleAssignmentRepository> logger)
    {
        _session = session;
        _rpc = rpc;
        _logger = logger;
    }

    public async Task<AssignmentMetadata> GetAssignmentMetadataAsync(int cmId, CancellationToken ct = default)
    {
        await _session.EnsureAuthenticatedAsync(false, ct);

        var viewUri = _session.BuildUri(_session.Settings.Endpoints.AssignViewPath, $"id={cmId}");
        var graderUri = _session.BuildUri(_session.Settings.Endpoints.AssignViewPath, $"id={cmId}&action=grader");

        var viewHtml = await _session.HttpClient.GetStringAsync(viewUri, ct);
        var graderHtml = await _session.HttpClient.GetStringAsync(graderUri, ct);

        var (assignId, contextId) = MoodleHtmlParser.ExtractGraderIds(graderHtml);
        var metadata = await MoodleHtmlParser.ParseAssignmentViewAsync(
            cmId, assignId, contextId, viewHtml, _session.Settings.BaseUrl, ct);

        _logger.LogInformation("Loaded assignment metadata cm={CmId} assign={AssignId} ctx={ContextId}.", cmId, assignId, contextId);
        return metadata;
    }

    public async Task<IReadOnlyList<ParticipantInfo>> GetParticipantsAsync(int assignId, CancellationToken ct = default)
    {
        var data = await _rpc.CallAsync(
            "mod_assign_list_participants",
            new
            {
                assignid = assignId.ToString(),
                groupid = "0",
                filter = string.Empty,
                onlyids = false,
                tablesort = true
            },
            ct);

        var participants = new List<ParticipantInfo>();
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in data.EnumerateArray())
            {
                var uid = p.GetProperty("id").GetInt32();
                var fullName = p.TryGetProperty("fullname", out var fn) ? fn.GetString() ?? string.Empty : string.Empty;
                var email = p.TryGetProperty("email", out var em) ? em.GetString() ?? string.Empty : string.Empty;
                var npm = DualKeyStudentMatcher.ExtractNpmFromEmail(email);
                var submitted = p.TryGetProperty("submitted", out var sub) && sub.ValueKind == JsonValueKind.True;
                var reqGrade = p.TryGetProperty("requiregrading", out var rg) && rg.ValueKind == JsonValueKind.True;

                participants.Add(new ParticipantInfo(uid, fullName, email, npm, submitted, reqGrade));
            }
        }

        _logger.LogInformation("Assign {AssignId}: {Count} participants loaded.", assignId, participants.Count);
        return participants;
    }

    public async Task<IReadOnlyDictionary<int, GradingTableRow>> GetGradingTableSnapshotAsync(int cmId, CancellationToken ct = default)
    {
        await _session.EnsureAuthenticatedAsync(false, ct);
        var uri = _session.BuildUri(_session.Settings.Endpoints.AssignViewPath, $"id={cmId}&action=grading");
        var html = await _session.HttpClient.GetStringAsync(uri, ct);
        return await MoodleHtmlParser.ParseGradingTableAsync(html, _session.Settings.BaseUrl, ct);
    }

    public async Task<byte[]> DownloadFileAsync(string url, CancellationToken ct = default)
    {
        await _session.EnsureAuthenticatedAsync(false, ct);
        var resp = await _session.HttpClient.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }
}
