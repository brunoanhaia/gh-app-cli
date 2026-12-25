using System.Globalization;
using GhApp.Git;
using GhApp.Support;

namespace GhApp.Credential;

internal sealed record CachedCredential(string Token, DateTimeOffset? ExpiresAt);

internal interface IGitCredentialCache
{
    Task<CachedCredential?> GetAsync(
        string domain,
        string key,
        CancellationToken cancellationToken = default
    );

    Task StoreAsync(
        string domain,
        string key,
        string username,
        string token,
        DateTimeOffset expires,
        CancellationToken cancellationToken = default
    );
}

internal sealed class GitCredentialCache : IGitCredentialCache
{
    private const int TimeoutSeconds = 3300;
    private static readonly long MaxUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();
    private readonly string? _socketPath;

    public GitCredentialCache(string? socketPath = null)
    {
        _socketPath = string.IsNullOrWhiteSpace(socketPath) ? null : socketPath;
    }

    public async Task<CachedCredential?> GetAsync(
        string domain,
        string key,
        CancellationToken cancellationToken = default
    )
    {
        ValidateField("domain", domain);
        ValidateField("key", key);
        var request = $"protocol=https\nhost={domain}\npath={key}\n\n";
        var result = await RunAsync("get", request, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new GhAppException(
                $"git credential-cache get failed: {Detail(result.StandardError, result.StandardOutput)}"
            );
        }

        return ParseGet(result.StandardOutput);
    }

    public async Task StoreAsync(
        string domain,
        string key,
        string username,
        string token,
        DateTimeOffset expires,
        CancellationToken cancellationToken = default
    )
    {
        ValidateField("domain", domain);
        ValidateField("key", key);
        ValidateField("username", username);
        ValidateField("token", token);
        var request =
            $"protocol=https\nhost={domain}\npath={key}\nusername={username}\npassword={token}\npassword_expiry_utc={expires.ToUnixTimeSeconds()}\n\n";
        var result = await RunAsync("store", request, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new GhAppException(
                $"git credential-cache store failed: {Detail(result.StandardError, result.StandardOutput)}"
            );
        }
    }

    internal static CachedCredential? ParseGet(string output)
    {
        string? token = null;
        DateTimeOffset? expires = null;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var separator = line.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            var name = line[..separator];
            var value = line[(separator + 1)..];
            if (name == "password")
            {
                token = value;
            }
            else if (
                name == "password_expiry_utc"
                && long.TryParse(
                    value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var unixSeconds
                )
                && unixSeconds > 0
                && unixSeconds <= MaxUnixSeconds
            )
            {
                expires = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }
        }

        return string.IsNullOrEmpty(token) ? null : new CachedCredential(token, expires);
    }

    private Task<GitResult> RunAsync(
        string action,
        string input,
        CancellationToken cancellationToken
    )
    {
        var args = new List<string> { "credential-cache", $"--timeout={TimeoutSeconds}" };
        if (_socketPath is not null)
        {
            args.Add($"--socket={_socketPath}");
        }
        args.Add(action);
        return ProcessExecutor.RunAsync(
            "git",
            args,
            input,
            cancellationToken,
            "git not found in PATH"
        );
    }

    private static void ValidateField(string name, string value)
    {
        if (value.Contains('\r') || value.Contains('\n') || value.Contains('\0'))
        {
            throw new GhAppException(
                $"credential cache {name} contains invalid control characters"
            );
        }
    }

    private static string Detail(string stderr, string stdout)
    {
        var detail = stderr.Trim();
        return detail.Length == 0 ? stdout.Trim() : detail;
    }
}
