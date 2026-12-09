using System.Net;
using System.Text.Json;
using IflabGrader.Core.Config;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleSessionManager
{
    private sealed record CachedCookie(string Name, string Value, string Path, string Domain);
    private sealed record CachedSession(
        string BaseUrl,
        string Username,
        string Sesskey,
        DateTimeOffset SavedAt,
        List<CachedCookie> Cookies);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HttpClient _httpClient;
    private readonly MoodleSettings _settings;
    private readonly ILogger<MoodleSessionManager> _logger;
    private readonly CookieContainer? _cookieContainer;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string? _sesskey;
    private bool _triedRestore;

    public MoodleSessionManager(
        HttpClient httpClient,
        MoodleSettings settings,
        ILogger<MoodleSessionManager> logger,
        CookieContainer? cookieContainer = null)
    {
        _httpClient = httpClient;
        _settings = settings;
        _logger = logger;
        _cookieContainer = cookieContainer;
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

            if (!forceRefresh && !_triedRestore)
            {
                _triedRestore = true;
                if (TryRestoreCachedSession())
                {
                    return _sesskey!;
                }
            }

            if (string.IsNullOrWhiteSpace(_settings.Username) || string.IsNullOrWhiteSpace(_settings.Password))
            {
                throw new InvalidOperationException("Moodle.Username and Moodle.Password must be configured in appsettings.json or environment variables.");
            }

            var loginUri = BuildUri(_settings.Endpoints.LoginPath);
            _logger.LogInformation("Authenticating Moodle user {Username} at {LoginUri}", _settings.Username, loginUri);

            using var loginPageResp = await _httpClient.GetAsync(loginUri, ct);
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

            using var postResp = await _httpClient.PostAsync(loginUri, formContent, ct);
            postResp.EnsureSuccessStatusCode();
            var dashHtml = await postResp.Content.ReadAsStringAsync(ct);

            var sesskey = MoodleHtmlParser.ExtractSesskey(dashHtml)
                ?? throw new InvalidOperationException("Moodle login succeeded HTTP-wise, but sesskey was not found. Check credentials.");

            _sesskey = sesskey;
            SaveSessionCache(sesskey);
            _logger.LogInformation("Moodle authentication succeeded.");
            return _sesskey;
        }
        finally
        {
            _authLock.Release();
        }
    }

    public async Task<string> GetAuthenticatedStringAsync(Uri uri, CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(false, ct);

        using var resp = await _httpClient.GetAsync(uri, ct);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync(ct);

        if (LooksLikeLoginRedirect(resp.RequestMessage?.RequestUri, html))
        {
            _logger.LogWarning("Moodle HTML request to {Uri} redirected to login; refreshing session and retrying.", uri);
            await EnsureAuthenticatedAsync(true, ct);
            using var retryResp = await _httpClient.GetAsync(uri, ct);
            retryResp.EnsureSuccessStatusCode();
            return await retryResp.Content.ReadAsStringAsync(ct);
        }

        return html;
    }

    public async Task<byte[]> GetAuthenticatedBytesAsync(Uri uri, CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(false, ct);

        using var resp = await _httpClient.GetAsync(uri, ct);
        resp.EnsureSuccessStatusCode();
        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            var html = await resp.Content.ReadAsStringAsync(ct);
            if (LooksLikeLoginRedirect(resp.RequestMessage?.RequestUri, html))
            {
                _logger.LogWarning("Moodle file download from {Uri} redirected to login; refreshing session and retrying.", uri);
                await EnsureAuthenticatedAsync(true, ct);
                using var retryResp = await _httpClient.GetAsync(uri, ct);
                retryResp.EnsureSuccessStatusCode();
                return await retryResp.Content.ReadAsByteArrayAsync(ct);
            }
        }

        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    private bool LooksLikeLoginRedirect(Uri? finalUri, string html)
    {
        var loginPath = _settings.Endpoints.LoginPath;
        if (finalUri is not null && !string.IsNullOrWhiteSpace(loginPath)
            && finalUri.AbsolutePath.Contains(loginPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return MoodleHtmlParser.ExtractLoginToken(html) is not null;
    }

    private string? ResolveCacheFilePath()
    {
        if (string.IsNullOrWhiteSpace(_settings.SessionCachePath))
        {
            return null;
        }

        return Path.IsPathRooted(_settings.SessionCachePath)
            ? _settings.SessionCachePath
            : Path.Combine(AppContext.BaseDirectory, _settings.SessionCachePath);
    }

    private bool TryRestoreCachedSession()
    {
        if (_cookieContainer is null)
        {
            return false;
        }

        var path = ResolveCacheFilePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            var cached = JsonSerializer.Deserialize<CachedSession>(json, JsonOptions);
            if (cached is null
                || string.IsNullOrWhiteSpace(cached.Sesskey)
                || !string.Equals(cached.BaseUrl.TrimEnd('/'), _settings.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(cached.Username, _settings.Username, StringComparison.Ordinal))
            {
                return false;
            }

            var baseUri = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            foreach (var c in cached.Cookies)
            {
                _cookieContainer.Add(baseUri, new Cookie(c.Name, c.Value, string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path, c.Domain));
            }

            _sesskey = cached.Sesskey;
            _logger.LogInformation("Restored cached Moodle session for {Username} (saved {SavedAt:u}).", _settings.Username, cached.SavedAt);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore Moodle session cache at {Path}; will re-authenticate.", path);
            return false;
        }
    }

    private void SaveSessionCache(string sesskey)
    {
        if (_cookieContainer is null)
        {
            return;
        }

        var path = ResolveCacheFilePath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var baseUri = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            var cookies = _cookieContainer.GetCookies(baseUri)
                .Cast<Cookie>()
                .Select(c => new CachedCookie(c.Name, c.Value, c.Path, c.Domain))
                .ToList();

            var payload = new CachedSession(_settings.BaseUrl, _settings.Username, sesskey, DateTimeOffset.UtcNow, cookies);
            File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist Moodle session cache at {Path}.", path);
        }
    }
}
