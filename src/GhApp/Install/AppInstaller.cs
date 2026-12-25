using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhApp.Cli;
using GhApp.Git;
using GhApp.GitHub;
using GhApp.Helper;
using GhApp.Services;
using GhApp.Settings;
using GhApp.Support;

namespace GhApp.Install;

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

    private readonly InstallInputResolver _inputs;
    private readonly IGitRunner _git;
    private readonly IGhAppService _service;

    public AppInstaller(ConsoleContext console, IGitRunner git, IGhAppService service)
    {
        _inputs = new InstallInputResolver(console);
        _git = git;
        _service = service;
    }

    public async Task<InstallResult> InstallAsync(
        InstallOptions options,
        CancellationToken cancellationToken = default
    )
    {
        var configDir = InstallInputResolver.ResolveConfigDir(options.ConfigDir);
        var configPath = Path.Combine(configDir, "config.json");
        var defaultKeyPath = Path.Combine(configDir, "private-key.pem");
        var (prefixDir, targetBinary, sourceBinary) = InstallInputResolver.ResolveBinaryTargets(
            options
        );

        var appId = _inputs.ResolveAppId(options.AppId);
        var (installationId, organization) = _inputs.ResolveInstallation(
            options.InstallationId,
            options.Organization
        );
        var keySource = _inputs.ResolveKeySource(
            options.KeySourcePath,
            defaultKeyPath,
            options.CopyKey
        );
        var targetKey = options.CopyKey ? defaultKeyPath : keySource!;
        var domain = InstallInputResolver.ResolveDomain(options.Domain);
        var username = InstallInputResolver.ResolveUsername(options.Username);

        ValidateOverwriteGuards(configPath, targetKey, keySource, options.Force, options.CopyKey);
        EnsureDirectories(prefixDir, configDir);

        var backupPath = BackupConfigIfNeeded(configPath, options.Force);
        var copiedFrom = options.CopyKey ? InstallPrivateKey(keySource, targetKey) : null;
        var aliasPath = InstallBinaryIfRequested(prefixDir, sourceBinary, targetBinary);
        var installedConfig = new InstalledConfig(
            appId,
            installationId,
            organization,
            targetKey,
            username,
            domain,
            configPath
        );
        WriteConfigFile(installedConfig);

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
            installedConfig,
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
            return "!" + HelperCommand.QuotePath(targetBinary);
        }
        return "!gh-app";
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

    private static void WriteConfigFile(InstalledConfig config)
    {
        var payload = new InstallConfigPayload(
            config.AppId,
            config.InstallationId,
            config.Organization,
            config.KeyPath,
            config.Username,
            config.Domain
        );
        var json = JsonSerializer.Serialize(payload, ConfigJsonOptions) + "\n";
        AtomicFile.WriteText(config.ConfigPath, json, SecretFileMode);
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

    private async Task<(SetupResult? Setup, BotIdentity? Identity)> RunPostInstallActionsAsync(
        InstallOptions options,
        InstalledConfig config,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(options.RepoPath) && !options.Verify)
        {
            return (null, null);
        }

        var settings = new AppSettings
        {
            AppId = config.AppId,
            InstallationId = config.InstallationId ?? 0,
            Organization = config.Organization ?? "",
            PrivateKeyFile = config.KeyPath,
            Username = config.Username,
            Domain = config.Domain,
            ConfigPath = config.ConfigPath,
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
}
