using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhApp.Cli;
using GhApp.Config;
using GhApp.Git;
using GhApp.GitHub;
using GhApp.Helper;
using GhApp.Services;
using GhApp.Settings;
using GhApp.Support;

namespace GhApp.Install;

internal sealed record InstallOptions(
    string? BinaryPath = null,
    string? PrefixDir = null,
    string? ConfigDir = null,
    string? AppId = null,
    string? InstallationId = null,
    string? Organization = null,
    string? KeySourcePath = null,
    string? Domain = null,
    string? Username = null,
    string? RepoPath = null,
    bool GlobalHelper = false,
    bool Verify = false,
    bool Force = false,
    bool CopyBinary = true,
    bool CopyKey = true
);

internal sealed record InstallResult(
    string? BinaryPath,
    string? AliasPath,
    string ConfigPath,
    string KeyPath,
    string? CopiedKeySourcePath,
    string? BackupConfigPath,
    string? GlobalCredentialKey,
    string? GlobalCredentialHelper,
    SetupResult? Setup,
    BotIdentity? Identity,
    bool PrefixInPath,
    string? PrefixDir
);

internal interface IAppInstaller
{
    Task<InstallResult> InstallAsync(
        InstallOptions options,
        CancellationToken cancellationToken = default
    );
}

internal sealed class AppInstaller : IAppInstaller
{
    private const UnixFileMode SecretFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode ExecutableFileMode =
        UnixFileMode.UserRead
        | UnixFileMode.UserWrite
        | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead
        | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead
        | UnixFileMode.OtherExecute;
    private const UnixFileMode PrivateDirMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ConsoleContext _console;
    private readonly IGitRunner _git;
    private readonly IGhAppService _service;

    public AppInstaller(ConsoleContext console, IGitRunner git, IGhAppService service)
    {
        _console = console;
        _git = git;
        _service = service;
    }

    public async Task<InstallResult> InstallAsync(
        InstallOptions options,
        CancellationToken cancellationToken = default
    )
    {
        var configDir = ResolveConfigDir(options.ConfigDir);
        var configPath = Path.Combine(configDir, "config.json");
        var defaultKeyPath = Path.Combine(configDir, "private-key.pem");
        var (prefixDir, targetBinary, sourceBinary) = ResolveBinaryTargets(options);

        var appId = ResolveAppId(options.AppId);
        var (installationId, organization) = ResolveInstallation(
            options.InstallationId,
            options.Organization
        );
        var keySource = ResolveKeySource(options.KeySourcePath, defaultKeyPath, options.CopyKey);
        var targetKey = options.CopyKey ? defaultKeyPath : keySource!;
        var domain = ResolveDomain(options.Domain);
        var username = ResolveUsername(options.Username);

        ValidateOverwriteGuards(configPath, targetKey, keySource, options.Force, options.CopyKey);
        EnsureDirectories(prefixDir, configDir);

        var backupPath = BackupConfigIfNeeded(configPath, options.Force);
        var copiedFrom = options.CopyKey ? InstallPrivateKey(keySource, targetKey) : null;
        var aliasPath = InstallBinaryIfRequested(prefixDir, sourceBinary, targetBinary);
        WriteConfigFile(
            configPath,
            appId,
            installationId,
            organization,
            targetKey,
            username,
            domain
        );

        var (globalKey, globalHelperValue) = await ConfigureGlobalHelperIfRequestedAsync(
            options.GlobalHelper,
            domain,
            targetBinary,
            aliasPath,
            options.CopyBinary,
            cancellationToken
        );
        var (setupResult, identity) = await RunPostInstallActionsAsync(
            options,
            appId,
            installationId,
            organization,
            targetKey,
            username,
            domain,
            configPath,
            cancellationToken
        );

        return new InstallResult(
            targetBinary,
            aliasPath,
            configPath,
            targetKey,
            copiedFrom,
            backupPath,
            globalKey,
            globalHelperValue,
            setupResult,
            identity,
            prefixDir is null || IsDirectoryInPath(prefixDir),
            prefixDir
        );
    }

    private static (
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

    private static string? InstallBinaryIfRequested(
        string? prefixDir,
        string? sourceBinary,
        string? targetBinary
    )
    {
        if (prefixDir is null || sourceBinary is null || targetBinary is null)
        {
            return null;
        }
        InstallBinary(sourceBinary, targetBinary);
        return CreateHelperAlias(prefixDir, targetBinary);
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

    private static string ResolveConfigDir(string? configDir)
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

    private long ResolveAppId(string? raw)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? Prompt("GitHub App ID") : raw.Trim();
        return ParsePositiveId(value, "App ID");
    }

    private (long? InstallationId, string? Organization) ResolveInstallation(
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

    private string? ResolveKeySource(string? rawKeyPath, string defaultTargetKey, bool copyKey)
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

    private static string ResolveDomain(string? rawDomain)
    {
        var value = string.IsNullOrWhiteSpace(rawDomain) ? "github.com" : rawDomain;
        var info = DomainInfo.Parse(value);
        return info.Domain;
    }

    private static string ResolveUsername(string? rawUsername)
    {
        var value = string.IsNullOrWhiteSpace(rawUsername) ? "x-access-token" : rawUsername.Trim();
        if (value.Contains('\r') || value.Contains('\n'))
        {
            throw new GhAppException("username contains a newline");
        }
        return value;
    }

    private static void ValidateOverwriteGuards(
        string configPath,
        string targetKey,
        string? keySource,
        bool force,
        bool copyKey
    )
    {
        if (File.Exists(configPath) && !force)
        {
            throw new GhAppException(
                $"config already exists: {configPath} (use -force to replace it)"
            );
        }

        if (!copyKey)
        {
            return;
        }

        var replacingKey = keySource is not null && !PathsEqual(keySource, targetKey);
        if (replacingKey && File.Exists(targetKey) && !force)
        {
            throw new GhAppException($"key already exists: {targetKey} (use -force to replace it)");
        }
        if (!replacingKey && !File.Exists(targetKey))
        {
            throw new GhAppException($"private key not found: {targetKey}");
        }
    }

    private static void EnsureDirectories(string? prefixDir, string configDir)
    {
        if (prefixDir is not null)
        {
            Directory.CreateDirectory(prefixDir);
        }
        var configDirExisted = Directory.Exists(configDir);
        Directory.CreateDirectory(configDir);
        if (!OperatingSystem.IsWindows() && !configDirExisted)
        {
            File.SetUnixFileMode(configDir, PrivateDirMode);
        }
    }

    private static string? BackupConfigIfNeeded(string configPath, bool force)
    {
        if (!force || !File.Exists(configPath))
        {
            return null;
        }
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var backupPath = $"{configPath}.bak.{stamp}.{suffix}";
        AtomicFile.CopyFile(configPath, backupPath, SecretFileMode);
        return backupPath;
    }

    private static string? InstallPrivateKey(string? keySource, string targetKey)
    {
        if (keySource is not null && !PathsEqual(keySource, targetKey))
        {
            AtomicFile.CopyFile(keySource, targetKey, SecretFileMode);
            return keySource;
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(targetKey, SecretFileMode);
        }
        return null;
    }

    private static void InstallBinary(string sourceBinary, string targetBinary)
    {
        if (PathsEqual(sourceBinary, targetBinary))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(targetBinary, ExecutableFileMode);
            }
            return;
        }
        AtomicFile.CopyFile(sourceBinary, targetBinary, ExecutableFileMode);
    }

    private static string? CreateHelperAlias(string prefixDir, string targetBinary)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        var aliasPath = Path.Combine(prefixDir, "git-credential-gh-app");
        var tempAlias = Path.Combine(prefixDir, $".git-credential-gh-app.{Guid.NewGuid():N}.tmp");
        try
        {
            File.CreateSymbolicLink(tempAlias, targetBinary);
            File.Move(tempAlias, aliasPath, overwrite: true);
            return aliasPath;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (File.Exists(tempAlias))
            {
                File.Delete(tempAlias);
            }
            throw new GhAppException(
                $"could not create helper alias {aliasPath}: {ex.Message}",
                ex
            );
        }
    }

    private static void WriteConfigFile(
        string configPath,
        long appId,
        long? installationId,
        string? organization,
        string targetKey,
        string username,
        string domain
    )
    {
        var payload = new InstallConfigPayload(
            appId,
            installationId,
            organization,
            targetKey,
            username,
            domain
        );
        var json = JsonSerializer.Serialize(payload, ConfigJsonOptions) + "\n";
        AtomicFile.WriteText(configPath, json, SecretFileMode);
    }

    private async Task<(string? Key, string? Helper)> ConfigureGlobalHelperIfRequestedAsync(
        bool globalHelper,
        string domain,
        string? targetBinary,
        string? aliasPath,
        bool copyBinary,
        CancellationToken cancellationToken
    )
    {
        if (!globalHelper)
        {
            return (null, null);
        }
        var credentialKey = $"credential.https://{domain}.helper";
        var helperValue = ResolveGlobalHelperValue(targetBinary, aliasPath, copyBinary);
        var unset = await _git.RunAsync(
            null,
            ["config", "--global", "--unset-all", credentialKey],
            cancellationToken
        );
        if (unset.ExitCode is not (0 or 5))
        {
            throw new GhAppException(
                $"git config --global --unset-all {credentialKey} failed: {unset.StandardError.Trim()}"
            );
        }
        await _git.RunCheckedAsync(
            null,
            ["config", "--global", "--add", credentialKey, ""],
            cancellationToken
        );
        await _git.RunCheckedAsync(
            null,
            ["config", "--global", "--add", credentialKey, helperValue],
            cancellationToken
        );
        return (credentialKey, helperValue);
    }

    internal static string ResolveGlobalHelperValue(
        string? targetBinary,
        string? aliasPath,
        bool copyBinary
    )
    {
        if (copyBinary && aliasPath is not null)
        {
            return "gh-app";
        }
        if (targetBinary is not null)
        {
            return "!" + HelperCommand.ShellQuote(targetBinary.Replace('\\', '/'));
        }
        return "!gh-app";
    }

    private async Task<(SetupResult? Setup, BotIdentity? Identity)> RunPostInstallActionsAsync(
        InstallOptions options,
        long appId,
        long? installationId,
        string? organization,
        string targetKey,
        string username,
        string domain,
        string configPath,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(options.RepoPath) && !options.Verify)
        {
            return (null, null);
        }

        var settings = new AppSettings
        {
            AppId = appId,
            InstallationId = installationId ?? 0,
            Organization = organization ?? "",
            PrivateKeyFile = targetKey,
            Username = username,
            Domain = domain,
            ConfigPath = configPath,
        };
        try
        {
            settings.ValidateAuth();
            settings.ValidateInstallation();

            SetupResult? setupResult = null;
            if (!string.IsNullOrWhiteSpace(options.RepoPath))
            {
                setupResult = await _service.SetupRepositoryAsync(
                    settings,
                    options.RepoPath,
                    cancellationToken
                );
            }

            BotIdentity? identity = null;
            if (options.Verify)
            {
                identity = await _service.GetIdentityAsync(
                    settings,
                    verify: true,
                    cancellationToken
                );
            }
            return (setupResult, identity);
        }
        finally
        {
            settings.ClearPrivateKey();
        }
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

    private static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private static bool IsDirectoryInPath(string directory)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        return pathEnv
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(TryNormalizeDir)
            .Any(entry => entry is not null && string.Equals(entry, normalizedDir, comparison));
    }

    private static string? TryNormalizeDir(string entry)
    {
        var trimmed = entry.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }
        try
        {
            return Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception ex)
            when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private sealed record InstallConfigPayload(
        [property: JsonPropertyName("appId")] long AppId,
        [property: JsonPropertyName("installationId")] long? InstallationId,
        [property: JsonPropertyName("organization")] string? Organization,
        [property: JsonPropertyName("privateKeyPath")] string PrivateKeyPath,
        [property: JsonPropertyName("username")] string Username,
        [property: JsonPropertyName("domain")] string Domain
    );
}
