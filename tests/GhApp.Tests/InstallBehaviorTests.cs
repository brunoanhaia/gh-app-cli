using System.Text.Json;
using GhApp.Cli;
using GhApp.Helper;
using GhApp.Install;
using GhApp.Services;
using GhApp.Setup;

namespace GhApp.Tests;

public sealed class InstallBehaviorTests
{
    [Fact]
    public async Task InitSkipsBinaryCopyAndRemindsToRemoveSourceKey()
    {
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "downloads"));
            var configDir = Path.Combine(root, "config");
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );

            var code = await dispatcher.RunAsync([
                "init",
                "--config-dir",
                configDir,
                "--app-id",
                "11",
                "--installation-id",
                "22",
                "--key",
                keySource,
            ]);

            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(configDir, "config.json")));
            Assert.True(File.Exists(Path.Combine(configDir, "private-key.pem")));
            var text = output.ToString();
            Assert.Contains("Configured:", text);
            Assert.DoesNotContain("binary:", text);
            Assert.Contains("consider removing the original", text);
            Assert.Contains(keySource, text);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task NoCopyKeyReferencesOriginalPathDirectly()
    {
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "keys"));
            var configDir = Path.Combine(root, "config");
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );

            var code = await dispatcher.RunAsync([
                "init",
                "--config-dir",
                configDir,
                "--app-id",
                "11",
                "--installation-id",
                "22",
                "--key",
                keySource,
                "--no-copy-key",
            ]);

            Assert.Equal(0, code);
            Assert.False(File.Exists(Path.Combine(configDir, "private-key.pem")));
            using var json = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(configDir, "config.json"))
            );
            Assert.Equal(keySource, json.RootElement.GetProperty("privateKeyPath").GetString());
            Assert.DoesNotContain("consider removing the original", output.ToString());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RejectsConfigFlagOnInstallAndInit()
    {
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            new StringWriter(),
            error,
            new StringReader(""),
            inputRedirected: true,
            new FakeGitHubAppClientFactory()
        );

        Assert.Equal(1, await dispatcher.RunAsync(["install", "-config", "x.json"]));
        Assert.Contains("--config-dir", error.ToString());
    }

    [Fact]
    public async Task GlobalHelperConfiguresDomainScopedKeyOnly()
    {
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            var fakeGit = new InstallTestSupport.RecordingGitRunner();
            var console = new ConsoleContext(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                true
            );
            var service = new GhAppService(
                new FakeGitHubAppClientFactory(),
                new RepositorySetup(fakeGit),
                new FakeExecutableResolver()
            );
            var installer = new AppInstaller(console, fakeGit, service);

            var result = await installer.InstallAsync(
                new InstallOptions(
                    BinaryPath: sourceBinary,
                    PrefixDir: prefixDir,
                    ConfigDir: configDir,
                    AppId: "55",
                    InstallationId: "66",
                    KeySourcePath: keySource,
                    Domain: "ghe.example.com",
                    GlobalHelper: true
                ),
                TestContext.Current.CancellationToken
            );

            Assert.Equal("credential.https://ghe.example.com.helper", result.GlobalCredentialKey);
            var expectedHelper = OperatingSystem.IsWindows()
                ? "!" + HelperCommand.QuotePath(Path.Combine(prefixDir, "gh-app.exe"))
                : "gh-app";
            Assert.Equal(expectedHelper, result.GlobalCredentialHelper);
            Assert.Contains(
                fakeGit.Calls,
                c =>
                    c.Args.SequenceEqual([
                        "config",
                        "--global",
                        "--unset-all",
                        "credential.https://ghe.example.com.helper",
                    ])
            );
            Assert.Contains(
                fakeGit.Calls,
                c =>
                    c.Args.SequenceEqual([
                        "config",
                        "--global",
                        "--add",
                        "credential.https://ghe.example.com.helper",
                        "",
                    ])
            );
            Assert.Contains(
                fakeGit.Calls,
                c =>
                    c.Args.SequenceEqual([
                        "config",
                        "--global",
                        "--add",
                        "credential.https://ghe.example.com.helper",
                        expectedHelper,
                    ])
            );
            Assert.DoesNotContain(fakeGit.Calls, c => c.Args.Contains("credential.helper"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ResolveGlobalHelperValueHandlesInitAndPlatforms()
    {
        Assert.Equal(
            "gh-app",
            AppInstaller.ResolveGlobalHelperValue(
                "/bin/gh-app",
                "/bin/git-credential-gh-app",
                copyBinary: true
            )
        );
        Assert.Equal(
            "!'C:/my bin/gh-app.exe'",
            AppInstaller.ResolveGlobalHelperValue(
                @"C:\my bin\gh-app.exe",
                aliasPath: null,
                copyBinary: true
            )
        );
        Assert.Equal(
            "!gh-app",
            AppInstaller.ResolveGlobalHelperValue(
                targetBinary: null,
                aliasPath: null,
                copyBinary: false
            )
        );
    }

    [Fact]
    public async Task RejectsInvalidIdsAndMissingKey()
    {
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );

            Assert.Equal(
                1,
                await dispatcher.RunAsync([
                    "install",
                    "--binary",
                    sourceBinary,
                    "--prefix",
                    prefixDir,
                    "--config-dir",
                    configDir,
                    "--app-id",
                    "0",
                    "--installation-id",
                    "10",
                ])
            );
            Assert.Equal(
                1,
                await dispatcher.RunAsync([
                    "install",
                    "--binary",
                    sourceBinary,
                    "--prefix",
                    prefixDir,
                    "--config-dir",
                    configDir,
                    "--app-id",
                    "10",
                    "--installation-id",
                    "20",
                    "--key",
                    Path.Combine(root, "missing.pem"),
                ])
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task UnixPermissionsAndAliasAreConfigured()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("POSIX file modes and symlinks are Unix-only.");
            return;
        }

        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );

            var code = await dispatcher.RunAsync([
                "install",
                "--binary",
                sourceBinary,
                "--prefix",
                prefixDir,
                "--config-dir",
                configDir,
                "--app-id",
                "12",
                "--installation-id",
                "34",
                "--key",
                keySource,
            ]);
            Assert.Equal(0, code);

            var installedBinary = Path.Combine(prefixDir, "gh-app");
            var alias = Path.Combine(prefixDir, "git-credential-gh-app");
            var secretMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var execMode =
                UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead
                | UnixFileMode.OtherExecute;

            Assert.Equal(execMode, File.GetUnixFileMode(installedBinary));
            Assert.Equal(secretMode, File.GetUnixFileMode(Path.Combine(configDir, "config.json")));
            Assert.Equal(
                secretMode,
                File.GetUnixFileMode(Path.Combine(configDir, "private-key.pem"))
            );
            Assert.Equal(installedBinary, new FileInfo(alias).LinkTarget);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
