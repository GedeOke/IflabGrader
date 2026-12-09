using IflabGrader.Core.Config;
using Microsoft.Extensions.Configuration;

namespace IflabGrader.Tests.Config;

public sealed class AppSettingsTests
{
    [Fact]
    public void AppsettingsExample_BindsAllRequiredSections()
    {
        var examplePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "IflabGrader.Cli", "appsettings.example.json"));

        Assert.True(File.Exists(examplePath), $"Missing {examplePath}");

        var config = new ConfigurationBuilder()
            .AddJsonFile(examplePath, optional: false)
            .Build();

        var settings = config.Get<AppSettings>();
        Assert.NotNull(settings);

        Assert.Equal("https://praktikum-iflab.gunadarma.ac.id", settings!.Moodle.BaseUrl);
        Assert.Equal("secrets/moodle-session.json", settings.Moodle.SessionCachePath);
        Assert.Equal("/login/index.php", settings.Moodle.Endpoints.LoginPath);
        Assert.Equal("/lib/ajax/service.php", settings.Moodle.Endpoints.AjaxServicePath);
        Assert.Equal("/mod/assign/view.php", settings.Moodle.Endpoints.AssignViewPath);
        Assert.Equal("/pluginfile.php", settings.Moodle.Endpoints.PluginFilePath);

        Assert.False(string.IsNullOrWhiteSpace(settings.Assistant.Name));
        Assert.Equal("https://sheets.googleapis.com/", settings.Google.Endpoints.SheetsApiBaseUrl);
        Assert.Equal("https://www.googleapis.com/drive/v3/", settings.Google.Endpoints.DriveApiBaseUrl);

        Assert.Equal("IFLab-Grading-Workspace", settings.Antigravity.ProjectName);
        Assert.False(string.IsNullOrWhiteSpace(settings.Antigravity.PromptInstructions));

        Assert.Equal(1, settings.Grading.MinScore);
        Assert.Equal(10, settings.Grading.MaxScore);
        Assert.Equal(0, settings.Grading.NonSubmissionScore);
        Assert.Equal(1, settings.Grading.PlagiarismScore);
        Assert.Equal(1, settings.Grading.LatePenaltyPoints);
        Assert.NotEmpty(settings.Spreadsheets);
    }
}
