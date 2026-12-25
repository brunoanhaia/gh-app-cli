using System.Globalization;
using GhApp.Cli;
using GhApp.Config;
using GhApp.GitHub;
using GhApp.Support;

namespace GhApp.Install;

internal sealed class InstallInputResolver
{
    private readonly ConsoleContext _console;

    public InstallInputResolver(ConsoleContext console)
    {
        _console = console;
    }

    public static (
        string? PrefixDir,
        string? TargetBinary,
        string? SourceBinary
    ) ResolveBinaryTargets(InstallOptions options)
    {
        if (!options.CopyBinary)
        {
            return (null, null, null);
        }
        var prefixDir = ResolvePrefixDir(options.PrefixDir);
        var binaryName = OperatingSystem.IsWindows() ? "gh-app.exe" : "gh-app";
        var targetBinary = Path.Combine(prefixDir, binaryName);
        var sourceBinary = ResolveSourceBinary(options.BinaryPath);
        return (prefixDir, targetBinary, sourceBinary);
    }

    public static string ResolveConfigDir(string? configDir)
    {
        if (!string.IsNullOrWhiteSpace(configDir))
        {
            return Path.GetFullPath(PathExpander.ExpandHome(configDir));
        }

        var userConfigPath = ConfigLoader.UserConfigPath();
        var dir = string.IsNullOrEmpty(userConfigPath)
            ? ""
            : Path.GetDirectoryName(userConfigPath) ?? "";
        if (dir.Length == 0)
        {
            throw new GhAppException("could not determine user config directory; pass -config-dir");
        }
        return Path.GetFullPath(dir);
    }

    public long ResolveAppId(string? raw)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? Prompt("GitHub App ID") : raw.Trim();
        return ParsePositiveId(value, "App ID");
    }

    public (long? InstallationId, string? Organization) ResolveInstallation(
        string? rawInstallationId,
        string? rawOrganization
    )
    {
        var installationText = (rawInstallationId ?? "").Trim();
        var orgText = (rawOrganization ?? "").Trim();

        if (installationText.Length == 0 && orgText.Length == 0)
        {
            installationText = Prompt(
                "Installation ID (leave blank to use organization)",
                allowEmpty: true
            );
            if (installationText.Length == 0)
            {
                orgText = Prompt("Organization");
            }
        }

        if (installationText.Length > 0)
        {
            return (ParsePositiveId(installationText, "installation ID"), null);
        }
        if (orgText.Length == 0)
        {
            throw new GhAppException("provide installation ID or organization");
        }
        return (null, orgText);
    }

    public string? ResolveKeySource(string? rawKeyPath, string defaultTargetKey, bool copyKey)
    {
        var text = (rawKeyPath ?? "").Trim();
        var needsPrompt = text.Length == 0 && (!copyKey || !File.Exists(defaultTargetKey));
        if (needsPrompt)
        {
            text = Prompt("Private key .pem path");
        }
        if (text.Length == 0)
        {
            return null;
        }
        var fullPath = Path.GetFullPath(PathExpander.ExpandHome(text));
        if (!File.Exists(fullPath))
        {
            throw new GhAppException($"private key not found: {fullPath}");
        }
        return fullPath;
    }

    public static string ResolveDomain(string? rawDomain)
    {
        var value = string.IsNullOrWhiteSpace(rawDomain) ? "github.com" : rawDomain;
        return DomainInfo.Parse(value).Domain;
    }

    public static string ResolveUsername(string? rawUsername)
    {
        var value = string.IsNullOrWhiteSpace(rawUsername) ? "x-access-token" : rawUsername.Trim();
        if (value.Contains('\r') || value.Contains('\n'))
        {
            throw new GhAppException("username contains a newline");
        }
        return value;
    }

    internal static string DefaultPrefixDir()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData
            );
            return string.IsNullOrWhiteSpace(localAppData)
                ? Path.GetFullPath(".")
                : Path.Combine(localAppData, "gh-app", "bin");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "bin");
    }

    private static string ResolvePrefixDir(string? prefix)
    {
        var raw = string.IsNullOrWhiteSpace(prefix) ? DefaultPrefixDir() : prefix;
        return Path.GetFullPath(PathExpander.ExpandHome(raw));
    }

    private static string ResolveSourceBinary(string? binaryPath)
    {
        if (!string.IsNullOrWhiteSpace(binaryPath))
        {
            var resolved = Path.GetFullPath(PathExpander.ExpandHome(binaryPath));
            if (!File.Exists(resolved))
            {
                throw new GhAppException($"binary not found: {resolved}");
            }
            return resolved;
        }

        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath) || IsDotnetHost(processPath))
        {
            throw new GhAppException(
                "cannot self-install when running via dotnet host; publish a single-file binary or pass -binary PATH"
            );
        }
        return Path.GetFullPath(processPath);
    }

    private static bool IsDotnetHost(string path)
    {
        var fileName = Path.GetFileName(path);
        return string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    private string Prompt(string label, bool allowEmpty = false)
    {
        if (_console.InputRedirected)
        {
            throw new GhAppException($"missing {label} (run interactively or pass a flag)");
        }
        _console.Out.Write($"{label}: ");
        _console.Out.Flush();
        var value = (_console.In.ReadLine() ?? "").Trim();
        if (value.Length == 0 && !allowEmpty)
        {
            throw new GhAppException($"missing {label}");
        }
        return value;
    }

    private static long ParsePositiveId(string raw, string label)
    {
        if (
            raw.Length == 0
            || !long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id <= 0
        )
        {
            throw new GhAppException($"{label} must be a positive integer");
        }
        return id;
    }
}
