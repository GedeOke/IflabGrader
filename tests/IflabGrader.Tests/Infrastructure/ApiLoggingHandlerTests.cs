using System.Net;
using System.Text;
using IflabGrader.Infrastructure.Logging;

namespace IflabGrader.Tests.Infrastructure;

public sealed class ApiLoggingHandlerTests
{
    private sealed class StubInnerHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public async Task LogsJsonRequestAndResponseVerbatimAsIs()
    {
        var logs = new List<string>();
        var handler = new ApiLoggingDelegatingHandler(logs.Add)
        {
            InnerHandler = new StubInnerHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[{\"error\":false,\"data\":[]}]", Encoding.UTF8, "application/json")
                })
        };

        using var client = new HttpClient(handler);
        using var reqContent = new StringContent("[{\"index\":0,\"methodname\":\"test\"}]", Encoding.UTF8, "application/json");
        var resp = await client.PostAsync("https://example.test/lib/ajax/service.php", reqContent);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("[{\"error\":false,\"data\":[]}]", await resp.Content.ReadAsStringAsync());
        Assert.Equal(2, logs.Count);
        Assert.Contains("[{\"index\":0,\"methodname\":\"test\"}]", logs[0]);
        Assert.Contains("[{\"error\":false,\"data\":[]}]", logs[1]);
    }

    [Fact]
    public async Task LogsBinaryPdfResponseAsMetadataPlaceholderWithoutRawBytes()
    {
        var logs = new List<string>();
        var pdfBytes = new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 };
        var handler = new ApiLoggingDelegatingHandler(logs.Add)
        {
            InnerHandler = new StubInnerHandler(_ =>
            {
                var msg = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(pdfBytes)
                };
                msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
                return msg;
            })
        };

        using var client = new HttpClient(handler);
        var resp = await client.GetAsync("https://example.test/pluginfile.php/1/file.pdf");

        Assert.Equal(pdfBytes, await resp.Content.ReadAsByteArrayAsync());
        Assert.Contains("<binary bytes=8 content-type=application/pdf>", logs[1]);
    }
}
