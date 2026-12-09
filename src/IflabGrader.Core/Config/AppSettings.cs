namespace IflabGrader.Core.Config;

public sealed class AppSettings
{
    public MoodleSettings Moodle { get; set; } = new();
    public AssistantSettings Assistant { get; set; } = new();
    public GoogleSettings Google { get; set; } = new();
    public AntigravitySettings Antigravity { get; set; } = new();
    public GradingSettings Grading { get; set; } = new();
    public List<SpreadsheetEntry> Spreadsheets { get; set; } = [];
}

public sealed class MoodleSettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string SessionCachePath { get; set; } = "secrets/moodle-session.json";
    public MoodleEndpoints Endpoints { get; set; } = new();
}

public sealed class MoodleEndpoints
{
    public string LoginPath { get; set; } = string.Empty;
    public string AjaxServicePath { get; set; } = string.Empty;
    public string AssignViewPath { get; set; } = string.Empty;
    public string PluginFilePath { get; set; } = string.Empty;
}

public sealed class AssistantSettings
{
    public string Name { get; set; } = string.Empty;
}

public sealed class GoogleSettings
{
    public string AuthMode { get; set; } = "OAuthDesktop";
    public string ClientSecretsPath { get; set; } = "secrets/google-oauth-client.json";
    public string TokenStorePath { get; set; } = "secrets/google-token-store";
    public GoogleEndpoints Endpoints { get; set; } = new();
}

public sealed class GoogleEndpoints
{
    public string SheetsApiBaseUrl { get; set; } = string.Empty;
    public string DriveApiBaseUrl { get; set; } = string.Empty;
}

public sealed class AntigravitySettings
{
    public string ProjectName { get; set; } = "IFLab-Grading-Workspace";
    public string WorkspaceRoot { get; set; } = "D:\\GradingWorkspace";
    public string PromptInstructions { get; set; } = string.Empty;
    public string RunnerMode { get; set; } = "Auto";
    public string CliCommand { get; set; } = "agy";
    public string CliArgsTemplate { get; set; } = "--dangerously-skip-permissions --disable-slash-commands {modelFlag} --add-dir \"{projectRoot}\" -p \"{prompt}\"";
    public string Model { get; set; } = "auto";
    public string ActivityEffort { get; set; } = "low";
    public string LaporanAkhirEffort { get; set; } = "medium";
    public int MaxConcurrency { get; set; } = 3;
    public int MaxRetries { get; set; } = 1;
    public string? ProjectId { get; set; }
    public int PollIntervalSeconds { get; set; } = 5;
    public int TimeoutMinutes { get; set; } = 15;
    public AntigravityEndpoints Endpoints { get; set; } = new();
}

public sealed class AntigravityEndpoints
{
    public string CreateConversationPath { get; set; } = "/product.v1.ConversationService/CreateConversation";
    public string GetConversationPath { get; set; } = "/product.v1.ConversationService/GetConversation";
}

public sealed class GradingSettings
{
    public int MinScore { get; set; } = 1;
    public int MaxScore { get; set; } = 10;
    public int NonSubmissionScore { get; set; } = 0;
    public int PlagiarismScore { get; set; } = 1;
    public int LatePenaltyPoints { get; set; } = 1;
    public int MinScoreAfterPenalty { get; set; } = 1;
    public bool SendStudentNotifications { get; set; } = false;
}

public sealed class SpreadsheetEntry
{
    public string Url { get; set; } = string.Empty;
    public string? Kelas { get; set; }
    public string? CourseName { get; set; }
    public string? TabName { get; set; }
    public int? CourseIdOverride { get; set; }
    public int? TotalMeetingsOverride { get; set; }
}
