using System.Diagnostics;
using System.Net.Http.Headers;
using NLog;

namespace IflabGrader.Infrastructure.Logging;

public sealed class ApiLoggingDelegatingHandler : DelegatingHandler
{
    private static readonly Logger ApiLogger = LogManager.GetLogger("ApiLogger");
    private static long _sequence;
    private readonly Action<string> _writeLog;

    public ApiLoggingDelegatingHandler()
        : this(msg => ApiLogger.Info(msg))
    {
    }

    public ApiLoggingDelegatingHandler(Action<string> writeLog)
    {
        _writeLog = writeLog;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var reqId = Interlocked.Increment(ref _sequence);
        var reqBody = await FormatContentAsync(request.Content, cancellationToken);
        _writeLog($"[REQ #{reqId}] {request.Method} {request.RequestUri} | Body: {reqBody}");

        var sw = Stopwatch.StartNew();
        var response = await base.SendAsync(request, cancellationToken);
        sw.Stop();

        var resBody = await FormatContentAsync(response.Content, cancellationToken);
        _writeLog($"[RES #{reqId}] {(int)response.StatusCode} ({sw.ElapsedMilliseconds}ms) {request.RequestUri} | Body: {resBody}");

        return response;
    }

    private static async Task<string> FormatContentAsync(HttpContent? content, CancellationToken ct)
    {
        if (content is null)
        {
            return "<empty>";
        }

        var mediaType = content.Headers.ContentType?.MediaType ?? string.Empty;
        if (IsBinaryMediaType(mediaType))
        {
            await content.LoadIntoBufferAsync(ct);
            var bytes = await content.ReadAsByteArrayAsync(ct);
            return $"<binary bytes={bytes.Length} content-type={mediaType}>";
        }

        await content.LoadIntoBufferAsync(ct);
        return await content.ReadAsStringAsync(ct);
    }

    private static bool IsBinaryMediaType(string mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return false;
        }

        return mediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("application/vnd.openxmlformats", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("font/", StringComparison.OrdinalIgnoreCase)
            || mediaType.Equals("application/zip", StringComparison.OrdinalIgnoreCase);
    }
}
