using System.CommandLine;
using System.Net;
using IflabGrader.Application.Services;
using IflabGrader.Cli;
using IflabGrader.Cli.Commands;
using IflabGrader.Core.Config;
using IflabGrader.Core.Repositories;
using IflabGrader.Infrastructure.Logging;
using IflabGrader.Infrastructure.Moodle;
using IflabGrader.Infrastructure.Sheets;
using IflabGrader.Infrastructure.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Extensions.Logging;

Console.OutputEncoding = System.Text.Encoding.UTF8;
LogManager.Setup().LoadConfigurationFromFile(Path.Combine(AppContext.BaseDirectory, "nlog.config"), optional: true);
var bootstrapLogger = LogManager.GetCurrentClassLogger();

try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables(prefix: "IFLAB__")
        .Build();

    var appSettings = configuration.Get<AppSettings>() ?? new AppSettings();

    var services = new ServiceCollection();
    services.AddSingleton(appSettings);
    services.AddSingleton(appSettings.Moodle);
    services.AddSingleton(appSettings.Google);
    services.AddSingleton(appSettings.Antigravity);
    services.AddSingleton(appSettings.Grading);

    services.AddLogging(builder =>
    {
        builder.ClearProviders();
        builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
        builder.AddNLog();
    });

    services.AddSingleton<CookieContainer>();
    services.AddSingleton(sp =>
    {
        var cookies = sp.GetRequiredService<CookieContainer>();
        var primaryHandler = new HttpClientHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AllowAutoRedirect = true
        };
        var loggingHandler = new ApiLoggingDelegatingHandler { InnerHandler = primaryHandler };
        return new HttpClient(loggingHandler);
    });

    services.AddSingleton<MoodleSessionManager>();
    services.AddSingleton<MoodleRpcClient>();
    services.AddSingleton<IMoodleCourseRepository, MoodleCourseRepository>();
    services.AddSingleton<IMoodleAssignmentRepository, MoodleAssignmentRepository>();
    services.AddSingleton<IMoodleGradingRepository, MoodleGradingRepository>();

    services.AddSingleton<GoogleAuthProvider>();
    services.AddSingleton<GoogleSheetsClient>();
    services.AddSingleton<GoogleDriveXlsxClient>();
    services.AddSingleton<ISpreadsheetRepository, SpreadsheetRepository>();

    services.AddSingleton<IGradingBatchRepository, GradingBatchRepository>();
    services.AddSingleton<IAuditLogRepository, AuditLogRepository>();
    services.AddSingleton<IAntigravityRunner, HybridAntigravityRunner>();

    services.AddSingleton<ScanService>();
    services.AddSingleton<FetchService>();
    services.AddSingleton<ReviewService>();
    services.AddSingleton<SummaryService>();
    services.AddSingleton<PushService>();
    services.AddSingleton<CleanService>();

    await using var provider = services.BuildServiceProvider();

    if (args.Length == 0)
    {
        return await InteractiveMenu.RunAsync(provider);
    }

    var root = new RootCommand("IFLab Grader CLI untuk automasi penilaian Moodle dan sinkronisasi Google Sheets dengan Antigravity.");
    root.Subcommands.Add(AutoCommand.Build(provider));
    root.Subcommands.Add(BackupCommand.Build(provider));
    root.Subcommands.Add(ScanCommand.Build(provider));
    root.Subcommands.Add(FetchCommand.Build(provider));
    root.Subcommands.Add(ReviewCommand.Build(provider));
    root.Subcommands.Add(SummaryCommand.Build(provider));
    root.Subcommands.Add(PushCommand.Build(provider));
    root.Subcommands.Add(CleanCommand.Build(provider));

    return await root.Parse(args).InvokeAsync();
}
catch (Exception ex)
{
    bootstrapLogger.Error(ex, "Unhandled fatal error in iflab-grader.");
    ConsoleUi.RenderErrorState(
        "Kesalahan Eksekusi",
        ex.Message,
        "Periksa log detail di logs/app-YYYY-MM-DD.log dan logs/api-YYYY-MM-DD.log.");
    return 1;
}
finally
{
    LogManager.Shutdown();
}
