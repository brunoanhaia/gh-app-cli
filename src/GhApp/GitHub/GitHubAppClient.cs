using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GhApp.Cli;
using GhApp.Settings;
using GhApp.Support;

namespace GhApp.GitHub;

internal sealed class GitHubAppClient : IGitHubAppClient
{
    private const int PageSize = 100;
    private const int MaxPages = 100;
    private const int MaxResponseBytes = 10 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string UserAgent = $"gh-app-dotnet/{VersionInfo.Version}";

    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _apiBase;
    private readonly DomainInfo _domain;
    private long? _installationId;
    private string? _cachedJwt;
    private DateTimeOffset _cachedJwtExpiresAt;

    public GitHubAppClient(AppSettings settings, HttpClient? http = null, string? apiBase = null)
    {
        _settings = settings;
        if (http is null)
        {
            _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            _ownsHttp = true;
        }
        else
        {
            _http = http;
            _ownsHttp = false;
        }
        _domain = DomainInfo.Parse(settings.Domain);
        _apiBase = (apiBase ?? _domain.ApiBase).TrimEnd('/');
    }

    public string ApiBase => _apiBase;

    public async Task<long> GetInstallationIdAsync(CancellationToken cancellationToken = default)
    {
        if (_installationId.HasValue)
        {
            return _installationId.Value;
        }
        if (_settings.InstallationId > 0)
        {
            _installationId = _settings.InstallationId;
            return _installationId.Value;
        }
        if (string.IsNullOrWhiteSpace(_settings.Organization))
        {
            throw new GhAppException("provide installationId or organization");
        }

        var jwt = CreateJwt();
        var path = "/orgs/" + Uri.EscapeDataString(_settings.Organization.Trim()) + "/installation";
        var installation = await SendAsync<GitHubInstallation>(
            HttpMethod.Get,
            path,
            jwt,
            cancellationToken
        );
        if (installation.Id <= 0)
        {
            throw new GhAppException("invalid installation returned by the API");
        }
        _installationId = installation.Id;
        return installation.Id;
    }

    public async Task<InstallationToken> CreateInstallationTokenAsync(
        long installationId,
        CancellationToken cancellationToken = default
    )
    {
        var jwt = CreateJwt();
        var path = $"/app/installations/{installationId}/access_tokens";
        var response = await SendAsync<GitHubTokenResponse>(
            HttpMethod.Post,
            path,
            jwt,
            cancellationToken
        );
        var token = response.Token?.Trim() ?? "";
        if (token.Length == 0)
        {
            throw new GhAppException("empty installation token returned by the API");
        }
        return new InstallationToken(
            token,
            response.ExpiresAt ?? DateTimeOffset.UtcNow.AddHours(1)
        );
    }

    public async Task<BotIdentity> GetIdentityAsync(
        bool verify,
        CancellationToken cancellationToken = default
    )
    {
        var jwt = CreateJwt();
        var app = await SendAsync<GitHubAppInfo>(HttpMethod.Get, "/app", jwt, cancellationToken);
        var slug = app.Slug?.Trim() ?? "";
        if (slug.Length == 0)
        {
            throw new GhAppException("empty app slug returned by the API");
        }

        var login = slug + "[bot]";
        string? bearer = null;
        int? repositories = null;
        if (verify)
        {
            var installationId = await GetInstallationIdAsync(cancellationToken);
            var token = await CreateInstallationTokenAsync(installationId, cancellationToken);
            bearer = token.Token;
            repositories = await GetRepositoryCountAsync(token.Token, cancellationToken);
        }

        var userPath = "/users/" + Uri.EscapeDataString(login);
        var user = await SendAsync<GitHubUser>(HttpMethod.Get, userPath, bearer, cancellationToken);
        if (user.Id <= 0)
        {
            throw new GhAppException($"user {login} has no id returned by the API");
        }

        var email = $"{user.Id}+{login}@users.noreply.{_domain.EmailDomain}";

        return new BotIdentity(slug, login, user.Id, email, repositories);
    }

    public async Task<IReadOnlyList<GitHubInstallation>> ListInstallationsAsync(
        CancellationToken cancellationToken = default
    )
    {
        var jwt = CreateJwt();
        var result = new List<GitHubInstallation>();
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                throw new GhAppException(
                    $"exceeded pagination limit ({MaxPages} pages) listing installations"
                );
            }
            var path = $"/app/installations?per_page={PageSize}&page={page}";
            var pageItems = await SendAsync<List<GitHubInstallation>>(
                HttpMethod.Get,
                path,
                jwt,
                cancellationToken
            );
            result.AddRange(pageItems);
            if (pageItems.Count < PageSize)
            {
                break;
            }
        }
        return result;
    }

    public async Task<RepositoryAccess> RepoInInstallationAsync(
        string fullName,
        string token,
        CancellationToken cancellationToken = default
    )
    {
        var totalCount = 0;
        var seen = 0;
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                throw new GhAppException(
                    $"exceeded pagination limit ({MaxPages} pages) listing installation repositories"
                );
            }
            var path = $"/installation/repositories?per_page={PageSize}&page={page}";
            var response = await SendAsync<GitHubRepositoriesResponse>(
                HttpMethod.Get,
                path,
                token,
                cancellationToken
            );
            if (page == 1)
            {
                totalCount = response.TotalCount;
            }
            var repositories = response.Repositories ?? [];
            foreach (var repository in repositories)
            {
                if (
                    string.Equals(repository.FullName, fullName, StringComparison.OrdinalIgnoreCase)
                )
                {
                    return new RepositoryAccess(true, totalCount);
                }
            }
            seen += repositories.Count;
            if (repositories.Count < PageSize || (totalCount > 0 && seen >= totalCount))
            {
                break;
            }
        }
        return new RepositoryAccess(false, totalCount);
    }

    public async Task<int> GetRepositoryCountAsync(
        string token,
        CancellationToken cancellationToken = default
    )
    {
        var response = await SendAsync<GitHubRepositoriesResponse>(
            HttpMethod.Get,
            "/installation/repositories?per_page=1",
            token,
            cancellationToken
        );
        return response.TotalCount;
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private string CreateJwt()
    {
        var now = DateTimeOffset.UtcNow;
        if (_cachedJwt is not null && _cachedJwtExpiresAt > now.AddMinutes(1))
        {
            return _cachedJwt;
        }
        var jwt = JwtFactory.Create(_settings.AppId, _settings.PrivateKeyPem, now);
        _cachedJwt = jwt;
        _cachedJwtExpiresAt = now.AddMinutes(9);
        return jwt;
    }

    private async Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        string? bearer,
        CancellationToken cancellationToken
    )
    {
        var url = _apiBase + path;
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(bearer))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );
        var body = await ReadBodyLimitedAsync(response.Content, path, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubApiException(response.StatusCode, path, body);
        }
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new GhAppException($"empty API response at {path}");
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(body, JsonOptions);
            if (result is null)
            {
                throw new GhAppException($"empty JSON response from the API at {path}");
            }
            return result;
        }
        catch (JsonException ex)
        {
            throw new GhAppException(
                $"invalid JSON response from the API at {path}: {ex.Message}",
                ex
            );
        }
    }

    private static async Task<string> ReadBodyLimitedAsync(
        HttpContent content,
        string path,
        CancellationToken cancellationToken
    )
    {
        if (content.Headers.ContentLength is > MaxResponseBytes)
        {
            throw new GhAppException($"API response at {path} exceeded {MaxResponseBytes} bytes");
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new GhAppException(
                    $"API response at {path} exceeded {MaxResponseBytes} bytes"
                );
            }
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
