using System.Text.Json;
using GhApp.Cli;
using GhApp.Git;
using GhApp.Install;
using GhApp.Support;

namespace GhApp.Tests;

public sealed class InstallTests
{
    [Fact]
    public async Task InstallsBinaryKeyAndConfigNonInteractively()
    {
        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");

            var output = new StringWriter();
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                error,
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
                "123456",
                "--installation-id",
                "7890",
                "--key",
                keySource,
                "--domain",
                "GHE.EXAMPLE.COM",
                "--username",
                "bot-user",
            ]);

            Assert.Equal(0, code);
            Assert.Equal("", error.ToString());

            var expectedBinary = Path.Combine(
                prefixDir,
                OperatingSystem.IsWindows() ? "gh-app.exe" : "gh-app"
            );
            var expectedKey = Path.Combine(configDir, "private-key.pem");
            var expectedConfig = Path.Combine(configDir, "config.json");

            Assert.True(File.Exists(expectedBinary));
            Assert.True(File.Exists(expectedKey));
            Assert.True(File.Exists(expectedConfig));

            using var json = JsonDocument.Parse(File.ReadAllText(expectedConfig));
            var doc = json.RootElement;
            Assert.Equal(123456, doc.GetProperty("appId").GetInt64());
            Assert.Equal(7890, doc.GetProperty("installationId").GetInt64());
            Assert.False(doc.TryGetProperty("organization", out _));
            Assert.Equal(expectedKey, doc.GetProperty("privateKeyPath").GetString());
            Assert.Equal("bot-user", doc.GetProperty("username").GetString());
            Assert.Equal("ghe.example.com", doc.GetProperty("domain").GetString());
            Assert.Contains("Installed:", output.ToString());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InstallsWithOrganizationAndInteractivePrompts()
    {
        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");

            var input = new StringReader($"42\n\nacme-org\n{keySource}\n");
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                input,
                inputRedirected: false,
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
            ]);

            Assert.Equal(0, code);
            using var json = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(configDir, "config.json"))
            );
            var doc = json.RootElement;
            Assert.Equal(42, doc.GetProperty("appId").GetInt64());
            Assert.Equal("acme-org", doc.GetProperty("organization").GetString());
            Assert.False(doc.TryGetProperty("installationId", out _));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RefusesOverwriteWithoutForceAndBacksUpWithForce()
    {
        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            Directory.CreateDirectory(configDir);
            var configPath = Path.Combine(configDir, "config.json");
            var targetKey = Path.Combine(configDir, "private-key.pem");
            File.WriteAllText(configPath, "{\"old\":true}\n");
            File.WriteAllText(targetKey, "old-key");

            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                error,
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );

            var refusedCode = await dispatcher.RunAsync([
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
                keySource,
            ]);
            Assert.Equal(1, refusedCode);
            Assert.Contains("force", error.ToString());
            Assert.Equal("{\"old\":true}\n", File.ReadAllText(configPath));

            var output = new StringWriter();
            var forceDispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                new FakeGitHubAppClientFactory()
            );
            var forceCode = await forceDispatcher.RunAsync([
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
                keySource,
                "--force",
            ]);
            Assert.Equal(0, forceCode);
            var backups = Directory.GetFiles(configDir, "config.json.bak.*");
            Assert.Single(backups);
            Assert.Equal("{\"old\":true}\n", File.ReadAllText(backups[0]));
            Assert.Equal(TestKeys.PrivateKeyPem, File.ReadAllText(targetKey));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InPlaceInstallAndVerifyAndRepoSetupWork()
    {
        var root = NewTempDir();
        try
        {
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            Directory.CreateDirectory(prefixDir);
            var binaryName = OperatingSystem.IsWindows() ? "gh-app.exe" : "gh-app";
            var inPlaceBinary = Path.Combine(prefixDir, binaryName);
            File.WriteAllText(inPlaceBinary, "binary");
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var repo = Path.Combine(root, "repo");
            await TestFiles.CreateRepositoryAsync(repo, "https://github.com/acme/repo.git");

            var factory = new FakeGitHubAppClientFactory();
            factory.Client.RepositoryCount = 12;
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: true,
                factory,
                new FakeExecutableResolver { Prefix = ["gh-app"] }
            );

            var code = await dispatcher.RunAsync([
                "install",
                "--binary",
                inPlaceBinary,
                "--prefix",
                prefixDir,
                "--config-dir",
                configDir,
                "--app-id",
                "100",
                "--installation-id",
                "200",
                "--key",
                keySource,
                "--repo",
                repo,
                "--verify",
            ]);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("Repository configured:", text);
            Assert.Contains("\"repositories\":12", text);
            Assert.Equal("binary", File.ReadAllText(inPlaceBinary));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InitSkipsBinaryCopyAndRemindsToRemoveSourceKey()
    {
        var root = NewTempDir();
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
        var root = NewTempDir();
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
    public async Task GlobalHelperConfiguresDomainScopedKeyOnly()
    {
        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
            var keySource = TestKeys.WriteKeyFile(Path.Combine(root, "src"));
            var prefixDir = Path.Combine(root, "bin");
            var configDir = Path.Combine(root, "config");
            var fakeGit = new RecordingGitRunner();
            var console = new ConsoleContext(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                true
            );
            var service = new GhApp.Services.GhAppService(
                new FakeGitHubAppClientFactory(),
                new GhApp.Setup.RepositorySetup(fakeGit),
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
                ? "!"
                    + GhApp.Helper.HelperCommand.ShellQuote(
                        Path.Combine(prefixDir, "gh-app.exe").Replace('\\', '/')
                    )
                : "gh-app";
            Assert.Equal(expectedHelper, result.GlobalCredentialHelper);
            Assert.Contains(
                fakeGit.Calls,
                c =>
                    c.SequenceEqual([
                        "config",
                        "--global",
                        "--unset-all",
                        "credential.https://ghe.example.com.helper",
                    ])
            );
            Assert.Contains(
                fakeGit.Calls,
                c =>
                    c.SequenceEqual([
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
                    c.SequenceEqual([
                        "config",
                        "--global",
                        "--add",
                        "credential.https://ghe.example.com.helper",
                        expectedHelper,
                    ])
            );
            Assert.DoesNotContain(fakeGit.Calls, c => c.Contains("credential.helper"));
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
        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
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

        var root = NewTempDir();
        try
        {
            var sourceBinary = CreateFakeBinary(root);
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

    private static string CreateFakeBinary(string root)
    {
        var path = Path.Combine(
            root,
            OperatingSystem.IsWindows() ? "src-gh-app.exe" : "src-gh-app"
        );
        File.WriteAllText(path, "fake-binary");
        return path;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gh-app-cs-install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class RecordingGitRunner : IGitRunner
    {
        public List<string[]> Calls { get; } = [];

        public Task<GitResult> RunAsync(
            string? repository,
            IReadOnlyList<string> args,
            CancellationToken cancellationToken = default
        )
        {
            Calls.Add(args.ToArray());
            return Task.FromResult(new GitResult(0, "", ""));
        }

        public Task<string> RunCheckedAsync(
            string? repository,
            IReadOnlyList<string> args,
            CancellationToken cancellationToken = default
        )
        {
            Calls.Add(args.ToArray());
            return Task.FromResult("");
        }

        public Task<string> PrepareRepoAsync(
            string path,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(path);

        public Task<string> GetRemoteUrlAsync(
            string repository,
            string name,
            CancellationToken cancellationToken = default
        ) => Task.FromResult("");

        public Task SetConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;

        public Task ReplaceAllConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;

        public Task AddConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> GetAllConfigAsync(
            string repository,
            string key,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<string>>([]);
    }
}
