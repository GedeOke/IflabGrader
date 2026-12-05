using System.Net;
using System.Text;
using IflabGrader.Core.Config;
using IflabGrader.Infrastructure.Workspace;
using Microsoft.Extensions.Logging.Abstractions;

namespace IflabGrader.Tests.Infrastructure;

public sealed class AntigravityRunnerTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) : HttpMessageHandler
    {
        private int _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _calls);
            return Task.FromResult(responder(request, n));
        }
    }

    [Fact]
    public async Task ConversationApi_CreatesConversationAndPollsUntilIdle()
    {
        var handler = new StubHandler((req, callNum) =>
        {
            Assert.Equal("csrf-xyz", req.Headers.GetValues("x-antigravity-csrf-token").Single());
            Assert.Equal("1", req.Headers.GetValues("Connect-Protocol-Version").Single());

            if (req.RequestUri!.AbsolutePath.EndsWith("CreateConversation"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"conversation\":{\"id\":\"conv-123\"}}", Encoding.UTF8, "application/json")
                };
            }

            var state = callNum == 2 ? "RUN_STATE_RUNNING" : "RUN_STATE_IDLE";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"id\":\"conv-123\",\"state\":{{\"runState\":\"{state}\"}}}}", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var settings = new AntigravitySettings
        {
            RunnerMode = "Auto",
            PollIntervalSeconds = 1,
            TimeoutMinutes = 1,
            PromptInstructions = "Nilai 1-10"
        };

        var runner = new HybridAntigravityRunner(
            settings,
            http,
            NullLogger<HybridAntigravityRunner>.Instance,
            getEnv: key => key switch
            {
                "ANTIGRAVITY_LS_ADDRESS" => "127.0.0.1:42000",
                "ANTIGRAVITY_CSRF_TOKEN" => "csrf-xyz",
                _ => null
            },
            cliExists: _ => false);

        var res = await runner.RunGradingAsync("D:\\IFLAB\\GradingWorkspace\\Proj", ["830_3IA20_P1_K"]);
        Assert.True(res.ExecutedAutomatically);
        Assert.Equal("ConversationApi", res.ModeUsed);
        Assert.Equal("conv-123", res.ConversationId);
    }

    [Fact]
    public async Task FallsBackToManualWhenNoCliAndNoEnvVarsPresent()
    {
        using var http = new HttpClient();
        var runner = new HybridAntigravityRunner(
            new AntigravitySettings { RunnerMode = "Auto" },
            http,
            NullLogger<HybridAntigravityRunner>.Instance,
            getEnv: _ => null,
            cliExists: _ => false);

        var res = await runner.RunGradingAsync("D:\\IFLAB\\GradingWorkspace\\Proj", ["830_3IA20_P1_K"]);
        Assert.False(res.ExecutedAutomatically);
        Assert.Equal("Manual", res.ModeUsed);
    }

    [Fact]
    public void FormatCliArguments_UsesLowEffortForActivityAndMediumEffortForLaporanAkhir()
    {
        using var http = new HttpClient();
        var runner = new HybridAntigravityRunner(
            new AntigravitySettings
            {
                Model = "flash",
                ActivityEffort = "low",
                LaporanAkhirEffort = "medium"
            },
            http,
            NullLogger<HybridAntigravityRunner>.Instance);

        var actArgs = runner.FormatCliArguments("D:\\Proj", "830_3IA20_P1_K", "Grade now");
        var laArgs = runner.FormatCliArguments("D:\\Proj", "830_3IA20_P1_LA", "Grade now");

        Assert.Contains("--disable-slash-commands", actArgs);
        Assert.Contains("--model flash", actArgs);
        Assert.Contains("--effort low", actArgs);
        Assert.Contains("--effort medium", laArgs);
    }
}
