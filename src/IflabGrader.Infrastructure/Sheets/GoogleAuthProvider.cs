using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Util.Store;
using IflabGrader.Core.Config;
using IflabGrader.Infrastructure.Logging;

namespace IflabGrader.Infrastructure.Sheets;

public sealed class ApiLoggingGoogleHttpClientFactory : HttpClientFactory
{
    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args)
    {
        var inner = base.CreateHandler(args);
        return new ApiLoggingDelegatingHandler { InnerHandler = inner };
    }
}

public sealed class GoogleAuthProvider
{
    private readonly GoogleSettings _settings;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private UserCredential? _credential;

    public GoogleAuthProvider(GoogleSettings settings)
    {
        _settings = settings;
    }

    public async Task<UserCredential> GetCredentialAsync(CancellationToken ct = default)
    {
        if (_credential is not null)
        {
            return _credential;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_credential is not null)
            {
                return _credential;
            }

            if (!File.Exists(_settings.ClientSecretsPath))
            {
                throw new FileNotFoundException(
                    $"Google OAuth client secrets file not found at '{_settings.ClientSecretsPath}'. Download Desktop OAuth credentials from Google Cloud Console.",
                    _settings.ClientSecretsPath);
            }

            using var stream = new FileStream(_settings.ClientSecretsPath, FileMode.Open, FileAccess.Read);
            var secrets = await GoogleClientSecrets.FromStreamAsync(stream, ct);
            var scopes = new[] { SheetsService.Scope.Spreadsheets, DriveService.Scope.Drive };

            _credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                secrets.Secrets,
                scopes,
                "user",
                ct,
                new FileDataStore(_settings.TokenStorePath, fullPath: true));

            return _credential;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<SheetsService> CreateSheetsServiceAsync(CancellationToken ct = default)
    {
        var cred = await GetCredentialAsync(ct);
        var initializer = new BaseClientService.Initializer
        {
            HttpClientInitializer = cred,
            ApplicationName = "IflabGrader",
            HttpClientFactory = new ApiLoggingGoogleHttpClientFactory()
        };

        var service = new SheetsService(initializer);
        if (!string.IsNullOrWhiteSpace(_settings.Endpoints.SheetsApiBaseUrl))
        {
            service.HttpClient.BaseAddress = new Uri(_settings.Endpoints.SheetsApiBaseUrl);
        }

        return service;
    }

    public async Task<DriveService> CreateDriveServiceAsync(CancellationToken ct = default)
    {
        var cred = await GetCredentialAsync(ct);
        var initializer = new BaseClientService.Initializer
        {
            HttpClientInitializer = cred,
            ApplicationName = "IflabGrader",
            HttpClientFactory = new ApiLoggingGoogleHttpClientFactory()
        };

        var service = new DriveService(initializer);
        if (!string.IsNullOrWhiteSpace(_settings.Endpoints.DriveApiBaseUrl))
        {
            service.HttpClient.BaseAddress = new Uri(_settings.Endpoints.DriveApiBaseUrl);
        }

        return service;
    }
}
