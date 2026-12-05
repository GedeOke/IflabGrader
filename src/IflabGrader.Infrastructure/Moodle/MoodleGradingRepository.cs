using System.Globalization;
using System.Text.Json;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleGradingRepository : IMoodleGradingRepository
{
    private readonly MoodleRpcClient _rpc;
    private readonly ILogger<MoodleGradingRepository> _logger;

    public MoodleGradingRepository(MoodleRpcClient rpc, ILogger<MoodleGradingRepository> logger)
    {
        _rpc = rpc;
        _logger = logger;
    }

    public async Task<GradingPanelForm> GetGradingPanelFormAsync(int contextId, int userId, CancellationToken ct = default)
    {
        var data = await _rpc.CallAsync(
            "core_get_fragment",
            new
            {
                component = "mod_assign",
                callback = "gradingpanel",
                contextid = contextId.ToString(CultureInfo.InvariantCulture),
                args = new object[]
                {
                    new { name = "userid", value = userId },
                    new { name = "attemptnumber", value = -1 },
                    new { name = "jsonformdata", value = "\"\"" }
                }
            },
            ct);

        var html = data.TryGetProperty("html", out var htmlProp) ? htmlProp.GetString() ?? string.Empty : string.Empty;
        return await MoodleHtmlParser.ParseGradingPanelFormAsync(contextId, userId, html, ct);
    }

    public async Task SubmitGradeAsync(
        int assignId,
        int contextId,
        int userId,
        int score,
        string feedback,
        bool sendStudentNotifications,
        CancellationToken ct = default)
    {
        var panel = await GetGradingPanelFormAsync(contextId, userId, ct);
        var fields = new Dictionary<string, string>(panel.FormFields, StringComparer.Ordinal)
        {
            ["grade"] = score.ToString(CultureInfo.InvariantCulture),
            ["assignfeedbackcomments_editor[text]"] = feedback ?? string.Empty,
            ["sendstudentnotifications"] = sendStudentNotifications ? "true" : "false"
        };

        var urlEncodedForm = string.Join("&", fields.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));

        // Moodle mod_assign/grading_panel.js sends JSON.stringify(form.serialize())
        var doubleEncodedJsonFormData = JsonSerializer.Serialize(urlEncodedForm);

        var response = await _rpc.CallAsync(
            "mod_assign_submit_grading_form",
            new
            {
                assignmentid = assignId,
                userid = userId,
                jsonformdata = doubleEncodedJsonFormData
            },
            ct);

        if (response.ValueKind == JsonValueKind.Array && response.GetArrayLength() > 0)
        {
            throw new InvalidOperationException(
                $"Moodle rejected grade submission for assign={assignId} user={userId}: {response.GetRawText()}");
        }

        _logger.LogInformation("Submitted grade {Score} for assign={AssignId} user={UserId}.", score, assignId, userId);
    }
}
