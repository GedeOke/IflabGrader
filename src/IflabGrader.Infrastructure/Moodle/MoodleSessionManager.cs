using IflabGrader.Core.Config;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleSessionManager
{
    private readonly HttpClient _httpClient;
    private readonly MoodleSettings _settings;
    private readonly ILogger<MoodleSessionManager> _logger;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string? _sesskey;

    public MoodleSessionManager(
        HttpClient httpClient,
        MoodleSettings settings,
        ILogger<MoodleSessionManager> logger)
    {
        _httpClient = httpClient;
        _settings = settings;
        _logger = logger;
    }

    public HttpClient HttpClient => _httpClient;
    public MoodleSettings Settings => _settings;

    public Uri BuildUri(string relativePath, string? query = null)
    {
        var baseUri = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
        var combined = new Uri(baseUri, relativePath.TrimStart('/'));
        if (string.IsNullOrWhiteSpace(query))
        {
            return combined;
        }

        var ub = new UriBuilder(combined) { Query = query.TrimStart('?') };
        return ub.Uri;
    }

    public async Task<string> EnsureAuthenticatedAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && !string.IsNullOrWhiteSpace(_sesskey))
        {
            return _sesskey;
        }

        await _authLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && !string.IsNullOrWhiteSpace(_sesskey))
            {
                return _sesskey;
            }

            if (string.IsNullOrWhiteSpace(_settings.Username) || string.IsNullOrWhiteSpace(_settings.Password))
            {
                throw new InvalidOperationException("Moodle.Username and Moodle.Password must be configured in appsettings.json or environment variables.");
            }

            var loginUri = BuildUri(_settings.Endpoints.LoginPath);
            _logger.LogInformation("Authenticating Moodle user {Username} at {LoginUri}", _settings.Username, loginUri);

            var loginPageResp = await _httpClient.GetAsync(loginUri, ct);
            loginPageResp.EnsureSuccessStatusCode();
            var loginHtml = await loginPageResp.Content.ReadAsStringAsync(ct);

            var loginToken = MoodleHtmlParser.ExtractLoginToken(loginHtml)
                ?? throw new InvalidOperationException("Could not extract logintoken from Moodle login page.");

            using var formContent = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["anchor"] = string.Empty,
                ["logintoken"] = loginToken,
                ["username"] = _settings.Username,
                ["password"] = _settings.Password
            });

            var postResp = await _httpClient.PostAsync(loginUri, formContent, ct);
            postResp.EnsureSuccessStatusCode();
            var dashHtml = await postResp.Content.ReadAsStringAsync(ct);

            var sesskey = MoodleHtmlParser.ExtractSesskey(dashHtml)
                ?? throw new InvalidOperationException("Moodle login succeeded HTTP-wise, but sesskey was not found. Check credentials.");

            _sesskey = sesskey;
            _logger.LogInformation("Moodle authentication succeeded.");
            return _sesskey;
        }
        finally
        {
            _authLock.Release();
        }
    }
}
