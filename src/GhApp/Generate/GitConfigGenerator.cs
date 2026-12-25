using GhApp.GitHub;
using GhApp.Helper;

namespace GhApp.Generate;

internal sealed record GenerateOptions(
    string Domain,
    string Username,
    long AppId,
    string PrivateKeyFile,
    IReadOnlyList<string> HelperPrefix,
    BotIdentity? Identity = null
);

internal static class GitConfigGenerator
{
    public static void Write(
        TextWriter writer,
        IReadOnlyList<GitHubInstallation> installations,
        GenerateOptions options
    )
    {
        var rawDomain = string.IsNullOrWhiteSpace(options.Domain) ? "github.com" : options.Domain;
        var domainInfo = DomainInfo.Parse(rawDomain);
        var domain = domainInfo.Domain;
        var username = string.IsNullOrWhiteSpace(options.Username)
            ? "x-access-token"
            : options.Username;
        var prefix = options.HelperPrefix.Count == 0 ? new[] { "gh-app" } : options.HelperPrefix;

        if (options.Identity is { } identity)
        {
            writer.Write("[user]\n");
            writer.Write($"\tname = {EscapeGit(identity.Login)}\n");
            writer.Write($"\temail = {EscapeGit(identity.Email)}\n");
        }

        foreach (var installation in installations)
        {
            var account = installation.Account;
            var context = ResolveContextUrl(account, domainInfo);

            var command = HelperCommand.Build(
                prefix,
                new HelperSpec(
                    options.AppId,
                    installation.Id,
                    options.PrivateKeyFile,
                    username,
                    domain
                )
            );

            writer.Write($"[credential \"{EscapeGit(context)}\"]\n");
            writer.Write("\tuseHttpPath = true\n");
            writer.Write($"\thelper = \"{EscapeGit(command)}\"\n");
        }

        writer.Write($"[credential \"https://{EscapeGit(domain)}\"]\n");
        writer.Write("\thelper = \"cache --timeout=43200\"\n");
        writer.Write($"[url \"https://{EscapeGit(domain)}\"]\n");
        if (domainInfo.Port is null)
        {
            writer.Write($"\tinsteadOf = git@{EscapeGit(domainInfo.Host)}:\n");
        }
        writer.Write($"\tinsteadOf = ssh://git@{EscapeGit(domainInfo.Host)}/\n");
    }

    private static string ResolveContextUrl(GitHubAccount? account, DomainInfo domainInfo)
    {
        var candidate = account?.HtmlUrl?.Trim().TrimEnd('/') ?? "";
        if (IsTrustedContextUrl(candidate, domainInfo))
        {
            return candidate;
        }

        var login = account?.Login?.Trim() ?? "";
        return login.Length == 0
            ? $"https://{domainInfo.Domain}"
            : $"https://{domainInfo.Domain}/{login}";
    }

    private static bool IsTrustedContextUrl(string candidate, DomainInfo domainInfo)
    {
        if (candidate.Length == 0 || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (
            !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
        )
        {
            return false;
        }
        return string.Equals(uri.Host, domainInfo.Host, StringComparison.OrdinalIgnoreCase)
            && IsExpectedPort(uri, domainInfo.Port);
    }

    private static bool IsExpectedPort(Uri uri, int? expectedPort)
    {
        return expectedPort is { } port ? uri.Port == port : uri.IsDefaultPort || uri.Port == 443;
    }

    internal static string EscapeGit(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t")
            .Replace("\r", " ");
    }
}
