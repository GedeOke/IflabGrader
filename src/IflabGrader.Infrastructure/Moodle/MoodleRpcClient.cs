using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleRpcClient
{
    private readonly MoodleSessionManager _session;
    private readonly ILogger<MoodleRpcClient> _logger;

    public MoodleRpcClient(MoodleSessionManager session, ILogger<MoodleRpcClient> logger)
    {
        _session = session;
        _logger = logger;
    }

    public async Task<JsonElement> CallAsync(string methodName, object args, CancellationToken ct = default)
    {
        var sesskey = await _session.EnsureAuthenticatedAsync(forceRefresh: false, ct);
        var (ok, data, errorCode, errorMsg) = await ExecuteOnceAsync(sesskey, methodName, args, ct);

        if (!ok && IsSessionExpiredError(errorCode))
        {
            _logger.LogWarning("Moodle session expired during {MethodName}; re-authenticating once.", methodName);
            sesskey = await _session.EnsureAuthenticatedAsync(forceRefresh: true, ct);
            (ok, data, errorCode, errorMsg) = await ExecuteOnceAsync(sesskey, methodName, args, ct);
        }

        if (!ok)
        {
            throw new InvalidOperationException($"Moodle RPC '{methodName}' failed [{errorCode}]: {errorMsg}");
        }

        return data;
    }

    private async Task<(bool Ok, JsonElement Data, string? ErrorCode, string? ErrorMessage)> ExecuteOnceAsync(
        string sesskey,
        string methodName,
        object args,
        CancellationToken ct)
    {
        var uri = _session.BuildUri(
            _session.Settings.Endpoints.AjaxServicePath,
            $"sesskey={Uri.EscapeDataString(sesskey)}&info={Uri.EscapeDataString(methodName)}");

        var payload = JsonSerializer.Serialize(new[]
        {
            new
            {
                index = 0,
                methodname = methodName,
                args
            }
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        var resp = await _session.HttpClient.PostAsync(uri, content, ct);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);

        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"Unexpected Moodle RPC response format for '{methodName}'.");
        }

        var first = doc.RootElement[0];
        var isError = first.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.True;
        if (isError)
        {
            var code = first.TryGetProperty("exception", out var ex) && ex.TryGetProperty("errorcode", out var ec)
                ? ec.GetString()
                : "unknown";
            var msg = first.TryGetProperty("exception", out var ex2) && ex2.TryGetProperty("message", out var em)
                ? em.GetString()
                : "Unknown Moodle RPC error";
            return (false, default, code, msg);
        }

        var dataElement = first.TryGetProperty("data", out var d) ? d.Clone() : default;
        return (true, dataElement, null, null);
    }

    private static bool IsSessionExpiredError(string? errorCode) =>
        string.Equals(errorCode, "servicerequireslogin", StringComparison.OrdinalIgnoreCase)
        || string.Equals(errorCode, "invalidsesskey", StringComparison.OrdinalIgnoreCase);
}
