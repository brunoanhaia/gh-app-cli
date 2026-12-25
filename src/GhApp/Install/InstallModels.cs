using System.Text.Json.Serialization;
using GhApp.GitHub;
using GhApp.Services;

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

internal sealed record InstalledConfig(
    long AppId,
    long? InstallationId,
    string? Organization,
    string KeyPath,
    string Username,
    string Domain,
    string ConfigPath
);

internal sealed record InstallConfigPayload(
    [property: JsonPropertyName("appId")] long AppId,
    [property: JsonPropertyName("installationId")] long? InstallationId,
    [property: JsonPropertyName("organization")] string? Organization,
    [property: JsonPropertyName("privateKeyPath")] string PrivateKeyPath,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("domain")] string Domain
);

internal interface IAppInstaller
{
    Task<InstallResult> InstallAsync(
        InstallOptions options,
        CancellationToken cancellationToken = default
    );
}
