using System.Collections.Concurrent;
using System.Net;
using System.Text;
using IflabGrader.Core.Config;
using IflabGrader.Core.Repositories;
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
    public void ParseAvailableModels_ExtractsModelIdsFromAgyModelsOutput()
    {
        var output = """
            Fetching available models...
            gemini-4-neon-high	Gemini 4 Neon (High)
            gemini-4-carbon-medium	Gemini 4 Carbon (Medium)
            gemini-4-carbon-low	Gemini 4 Carbon (Low)
            """;

        var models = HybridAntigravityRunner.ParseAvailableModels(output);
        Assert.Equal(["gemini-4-neon-high", "gemini-4-carbon-medium", "gemini-4-carbon-low"], models);
    }

    [Fact]
    public void FormatCliArguments_AutoDetectsLowAndMediumModelsAndOmitsFlagWhenEmpty()
    {
        using var http = new HttpClient();
        var runner = new HybridAntigravityRunner(
            new AntigravitySettings
            {
                Model = "auto",
                ActivityEffort = "low",
                LaporanAkhirEffort = "medium"
            },
            http,
            NullLogger<HybridAntigravityRunner>.Instance);

        var discovered = new[] { "gemini-4-neon-low", "gemini-4-carbon-low", "gemini-4-carbon-medium" };
        var actArgs = runner.FormatCliArguments("D:\\Proj", "830_3IA20_P1_K", "Grade now", discovered);
        var laArgs = runner.FormatCliArguments("D:\\Proj", "830_3IA20_P1_LA", "Grade now", discovered);
        var fallbackArgs = runner.FormatCliArguments("D:\\Proj", "830_3IA20_P1_K", "Grade now", []);

        Assert.Contains("--disable-slash-commands", actArgs);
        Assert.Contains("--model gemini-4-carbon-low", actArgs);
        Assert.Contains("--model gemini-4-carbon-medium", laArgs);
        Assert.DoesNotContain("--model", fallbackArgs);
        Assert.DoesNotContain("  ", fallbackArgs);
    }

    [Fact]
    public async Task CliRunner_RetriesFailedBatchOnceAndReportsLiveProgress()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_runner_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var attempts = new ConcurrentDictionary<string, int>();
            var progressEvents = new ConcurrentBag<AntigravityBatchProgress>();

            using var http = new HttpClient();
            var runner = new HybridAntigravityRunner(
                new AntigravitySettings
                {
                    RunnerMode = "Cli",
                    CliCommand = "agy",
                    Model = "auto",
                    MaxConcurrency = 2,
                    MaxRetries = 1
                },
                http,
                NullLogger<HybridAntigravityRunner>.Instance,
                cliExists: _ => true,
                runProcess: (_, args, _, _) =>
                {
                    if (args == "models")
                    {
                        return Task.FromResult((0, "Fetching available models...\ngemini-4-carbon-low\tCarbon Low\ngemini-4-carbon-medium\tCarbon Med\n", string.Empty));
                    }

                    var batchId = args.Contains("B1_K") ? "B1_K" : "B2_LA";
                    var attempt = attempts.AddOrUpdate(batchId, 1, (_, prev) => prev + 1);
                    if (batchId == "B1_K" && attempt == 1)
                    {
                        return Task.FromResult((1, string.Empty, "transient error"));
                    }

                    return Task.FromResult((0, "DONE", string.Empty));
                });

            var res = await runner.RunGradingAsync(tempRoot, ["B1_K", "B2_LA"], CancellationToken.None, p => progressEvents.Add(p));

            Assert.True(res.ExecutedAutomatically);
            Assert.Equal("Cli", res.ModeUsed);
            Assert.Equal(2, attempts["B1_K"]);
            Assert.Equal(1, attempts["B2_LA"]);
            Assert.Contains(progressEvents, p => p.BatchId == "B1_K" && p.Status.StartsWith("Retrying"));
            Assert.Contains(progressEvents, p => p.BatchId == "B1_K" && p.Status == "Done");
            Assert.Contains(progressEvents, p => p.BatchId == "B2_LA" && p.Status == "Done");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CliRunner_RetriesWhenDraftStillHasPendingAiEntries()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "iflab_pending_" + Guid.NewGuid().ToString("N"));
        var batchDir = Path.Combine(tempRoot, "batches", "B1_K");
        Directory.CreateDirectory(batchDir);
        var draftPath = Path.Combine(batchDir, "grades-draft.json");
        await File.WriteAllTextAsync(draftPath, """{"batchId":"B1_K","entries":[{"workStatus":"NeedsAiGrading","finalScore":null}]}""");

        try
        {
            var callCount = 0;
            using var http = new HttpClient();
            var runner = new HybridAntigravityRunner(
                new AntigravitySettings
                {
                    RunnerMode = "Cli",
                    CliCommand = "agy",
                    MaxConcurrency = 1,
                    MaxRetries = 1
                },
                http,
                NullLogger<HybridAntigravityRunner>.Instance,
                cliExists: _ => true,
                runProcess: async (_, args, _, _) =>
                {
                    if (args == "models")
                    {
                        return (0, string.Empty, string.Empty);
                    }

                    var n = Interlocked.Increment(ref callCount);
                    if (n == 2)
                    {
                        await File.WriteAllTextAsync(draftPath, """{"batchId":"B1_K","entries":[{"workStatus":"NeedsAiGrading","finalScore":8}]}""");
                    }

                    return (0, "DONE", string.Empty);
                });

            var res = await runner.RunGradingAsync(tempRoot, ["B1_K"]);

            Assert.True(res.ExecutedAutomatically);
            Assert.Equal(2, callCount);
            Assert.Contains("1/1", res.Message);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
