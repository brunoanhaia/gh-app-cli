using System.Text;
using GhApp.Cli;
using GhApp.Credential;
using GhApp.Git;
using GhApp.GitHub;

namespace GhApp.Tests;

[CollectionDefinition("EnvironmentVariableTests", DisableParallelization = true)]
public sealed class EnvironmentVariableCollection { }

[Collection("EnvironmentVariableTests")]
public sealed class CommandDispatcherTests
{
    [Fact]
    public async Task CredentialStoreDrainsInput()
    {
        var input = new StringReader("protocol=https\nhost=github.com\n\n");
        var output = new StringWriter();
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            output,
            error,
            input,
            inputRedirected: true,
            new FakeGitHubAppClientFactory()
        );

        var code = await dispatcher.RunAsync(["credential", "store"]);
        Assert.Equal(0, code);
        Assert.Equal(-1, input.Peek());
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public async Task CredentialGetHostMismatchDoesNotCallApi()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var factory = new FakeGitHubAppClientFactory();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader("protocol=https\nhost=gitlab.com\n\n"),
                inputRedirected: true,
                factory
            );

            var code = await dispatcher.RunAsync(["credential", "get", "-config", configPath]);
            Assert.Equal(0, code);
            Assert.Null(factory.LastSettings);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task CredentialGetWritesToken()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.Token = new InstallationToken(
                "ghs_test",
                DateTimeOffset.FromUnixTimeSeconds(1_900_000_000)
            );
            var output = new StringWriter();
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                error,
                new StringReader("protocol=https\nhost=github.com\n\n"),
                inputRedirected: true,
                factory
            );

            var code = await dispatcher.RunAsync(["credential", "get", "-config", configPath]);
            Assert.Equal(0, code);
            Assert.Equal(
                "username=x-access-token\npassword=ghs_test\npassword_expiry_utc=1900000000\n",
                output.ToString()
            );
            Assert.Equal("", error.ToString());
            Assert.True(factory.Client.Disposed);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task CredentialGetSupportsDirectHelperInvocation()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.Token = new InstallationToken(
                "ghs_direct",
                DateTimeOffset.FromUnixTimeSeconds(1_900_000_000)
            );
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader("protocol=https\nhost=github.com\n\n"),
                inputRedirected: true,
                factory
            );

            var code = await dispatcher.RunAsync(["get", "-config", configPath]);
            Assert.Equal(0, code);
            Assert.Equal(
                "username=x-access-token\npassword=ghs_direct\npassword_expiry_utc=1900000000\n",
                output.ToString()
            );
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task HelperModeIgnoresUnknownOperations()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            output,
            error,
            new StringReader(""),
            inputRedirected: false,
            new FakeGitHubAppClientFactory()
        );

        var code = await dispatcher.RunAsync(["-config", "missing.json", "future-operation"]);
        Assert.Equal(0, code);
        Assert.Equal("", output.ToString());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task HelperModeIgnoresUnknownPipedOperation()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            output,
            error,
            new StringReader(""),
            inputRedirected: true,
            new FakeGitHubAppClientFactory()
        );

        var code = await dispatcher.RunAsync(["future-operation"]);
        Assert.Equal(0, code);
        Assert.Equal("", output.ToString());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task CredentialGetFailureWritesQuit()
    {
        var workspace = NewWorkspace(out var _);
        try
        {
            var missingKey = Path.Combine(workspace, "missing.pem");
            var configPath = TestFiles.WriteConfig(workspace, missingKey);
            var factory = new FakeGitHubAppClientFactory();
            var output = new StringWriter();
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                error,
                new StringReader("protocol=https\nhost=github.com\n\n"),
                inputRedirected: true,
                factory
            );

            var code = await dispatcher.RunAsync(["credential", "get", "-config", configPath]);
            Assert.Equal(1, code);
            Assert.Equal("quit=1\n", output.ToString());
            Assert.Contains("could not read private key", error.ToString());
            Assert.Null(factory.LastSettings);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task IdentityWritesJsonWithPlusUnescaped()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var factory = new FakeGitHubAppClientFactory();
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory
            );

            var code = await dispatcher.RunAsync(["identity", "-config", configPath]);
            Assert.Equal(0, code);
            var json = output.ToString();
            Assert.Contains("\"slug\":\"orih-agent\"", json);
            Assert.Contains("+orih-agent[bot]@users.noreply.github.com", json);
            Assert.DoesNotContain("repositories", json);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task IdentityVerifyIncludesRepositoryCount()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.RepositoryCount = 39;
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory
            );

            var code = await dispatcher.RunAsync(["identity", "--verify", "-config", configPath]);
            Assert.Equal(0, code);
            Assert.Contains("\"repositories\":39", output.ToString());
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task GenerateWritesUtf8WithoutBom()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var outputPath = Path.Combine(workspace, "generated.gitconfig");
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.Installations =
            [
                new GitHubInstallation(7, new GitHubAccount("acme", "https://github.com/acme")),
            ];
            var resolver = new FakeExecutableResolver { Prefix = ["gh-app"] };
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                error,
                new StringReader(""),
                inputRedirected: false,
                factory,
                resolver
            );

            var code = await dispatcher.RunAsync([
                "generate",
                "-config",
                configPath,
                "-output",
                outputPath,
                "-include-user",
            ]);
            Assert.Equal(0, code);
            var bytes = File.ReadAllBytes(outputPath);
            Assert.NotEqual(0xEF, bytes[0]);
            var text = Encoding.UTF8.GetString(bytes);
            Assert.Contains("[user]", text);
            Assert.Contains("name = orih-agent[bot]", text);
            Assert.Contains("email = 347995100+orih-agent[bot]@users.noreply.github.com", text);
            Assert.Contains("[credential \"https://github.com/acme\"]", text);
            Assert.Contains("!gh-app -appId 123", text);
            Assert.Contains("config written to", error.ToString());
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task SetupConfiguresRepositoryLocally()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var repository = Path.Combine(workspace, "repo");
            await TestFiles.CreateRepositoryAsync(repository, "https://github.com/acme/repo.git");
            var factory = new FakeGitHubAppClientFactory();
            var resolver = new FakeExecutableResolver { Prefix = ["gh-app"] };
            var output = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                output,
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory,
                resolver
            );

            var code = await dispatcher.RunAsync(["setup", "-config", configPath, repository]);
            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("Repository configured", text);
            Assert.Contains("--format=\"%an <%ae>%n%cn <%ce>\"", text);
            Assert.DoesNotContain("%\"", text);

            var git = new GitRunner();
            var cancellationToken = TestContext.Current.CancellationToken;
            Assert.Equal(
                ["orih-agent[bot]"],
                await git.GetAllConfigAsync(repository, "user.name", cancellationToken)
            );
            Assert.Equal(
                ["347995100+orih-agent[bot]@users.noreply.github.com"],
                await git.GetAllConfigAsync(repository, "user.email", cancellationToken)
            );
            var general = await git.GetAllConfigAsync(
                repository,
                "credential.helper",
                cancellationToken
            );
            Assert.Empty(general);
            var github = await git.GetAllConfigAsync(
                repository,
                "credential.https://github.com.helper",
                cancellationToken
            );
            Assert.Equal(2, github.Count);
            Assert.Equal("", github[0]);
            Assert.StartsWith("!gh-app -appId", github[1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task SetupRejectsSshRemoteBeforeApi()
    {
        var workspace = NewWorkspace(out var configPath);
        try
        {
            var repository = Path.Combine(workspace, "repo");
            await TestFiles.CreateRepositoryAsync(repository, "git@github.com:acme/repo.git");
            var factory = new FakeGitHubAppClientFactory();
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                error,
                new StringReader(""),
                inputRedirected: false,
                factory
            );

            var code = await dispatcher.RunAsync(["setup", "-config", configPath, repository]);
            Assert.Equal(1, code);
            Assert.Contains("HTTPS", error.ToString());
            Assert.Null(factory.LastSettings);
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task GhUsesCachedTokenAndForwardsArguments()
    {
        var workspace = NewWorkspace(out var configPath);
        var previousConfig = Environment.GetEnvironmentVariable("GH_APP_CONFIG");
        try
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", configPath);
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.InstallationId = 456;
            var cache = new FakeGitCredentialCache
            {
                Value = new CachedCredential("ghs_cached", DateTimeOffset.UtcNow.AddHours(1)),
            };
            var gh = new FakeGhCliRunner { ExitCode = 7 };
            var error = new StringWriter();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                error,
                new StringReader(""),
                inputRedirected: false,
                factory,
                credentialCache: cache,
                ghCli: gh
            );

            var code = await dispatcher.RunAsync([
                "gh",
                "repo",
                "view",
                "acme/repo",
                "--json",
                "name",
            ]);

            Assert.Equal(7, code);
            Assert.True(cache.GetCalled);
            Assert.False(cache.StoreCalled);
            Assert.Equal("github.com", cache.LastDomain);
            Assert.Equal("gh-app/123/456", cache.LastKey);
            Assert.Equal("ghs_cached", gh.LastToken);
            Assert.Equal(
                new[] { "repo", "view", "acme/repo", "--json", "name" },
                gh.LastArgs.ToArray()
            );
            Assert.Equal("", error.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", previousConfig);
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task GhMintsAndStoresTokenOnCacheMiss()
    {
        var workspace = NewWorkspace(out var configPath);
        var previousConfig = Environment.GetEnvironmentVariable("GH_APP_CONFIG");
        try
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", configPath);
            var factory = new FakeGitHubAppClientFactory();
            factory.Client.InstallationId = 456;
            var expires = DateTimeOffset.UtcNow.AddHours(1);
            factory.Client.Token = new InstallationToken("ghs_new", expires);
            var cache = new FakeGitCredentialCache();
            var gh = new FakeGhCliRunner();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory,
                credentialCache: cache,
                ghCli: gh
            );

            var code = await dispatcher.RunAsync(["gh", "api", "user"]);

            Assert.Equal(0, code);
            Assert.True(cache.StoreCalled);
            Assert.Equal("github.com", cache.LastDomain);
            Assert.Equal("gh-app/123/456", cache.LastKey);
            Assert.Equal("x-access-token", cache.LastUsername);
            Assert.Equal("ghs_new", cache.LastToken);
            Assert.Equal(expires, cache.LastExpires);
            Assert.Equal("ghs_new", gh.LastToken);
            Assert.Equal(new[] { "api", "user" }, gh.LastArgs.ToArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", previousConfig);
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task GhRefreshesExpiredCachedToken()
    {
        var workspace = NewWorkspace(out var configPath);
        var previousConfig = Environment.GetEnvironmentVariable("GH_APP_CONFIG");
        try
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", configPath);
            var factory = new FakeGitHubAppClientFactory();
            var expires = DateTimeOffset.UtcNow.AddHours(1);
            factory.Client.Token = new InstallationToken("ghs_fresh", expires);
            var cache = new FakeGitCredentialCache
            {
                Value = new CachedCredential("ghs_expired", DateTimeOffset.UtcNow.AddMinutes(-1)),
            };
            var gh = new FakeGhCliRunner();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory,
                credentialCache: cache,
                ghCli: gh
            );

            var code = await dispatcher.RunAsync(["gh", "repo", "list"]);

            Assert.Equal(0, code);
            Assert.True(cache.StoreCalled);
            Assert.Equal("ghs_fresh", cache.LastToken);
            Assert.Equal("ghs_fresh", gh.LastToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", previousConfig);
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task VersionAndHelp()
    {
        var dispatcher = TestFiles.CreateDispatcher(
            new StringWriter(),
            new StringWriter(),
            new StringReader(""),
            inputRedirected: false,
            new FakeGitHubAppClientFactory()
        );
        Assert.Equal(0, await dispatcher.RunAsync(["version"]));
        Assert.Equal(1, await dispatcher.RunAsync([]));
        Assert.Equal(0, await dispatcher.RunAsync(["help"]));
    }

    [Fact]
    public async Task GenerateOutputPreservesExistingFileOnWriteFailure()
    {
        var workspace = NewWorkspace(out var configPath);
        UnixFileMode? originalDirectoryMode = null;
        try
        {
            var targetPath = Path.Combine(workspace, "existing.gitconfig");
            File.WriteAllText(targetPath, "original-content");
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(targetPath, FileAttributes.ReadOnly);
            }
            else
            {
                // rename(2) requires write permission on the directory, not the target file.
                originalDirectoryMode = File.GetUnixFileMode(workspace);
                File.SetUnixFileMode(workspace, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            try
            {
                var factory = new FakeGitHubAppClientFactory();
                var dispatcher = TestFiles.CreateDispatcher(
                    new StringWriter(),
                    new StringWriter(),
                    new StringReader(""),
                    inputRedirected: false,
                    factory
                );

                var code = await dispatcher.RunAsync([
                    "generate",
                    "-config",
                    configPath,
                    "-output",
                    targetPath,
                ]);
                Assert.Equal(1, code);
                Assert.Equal("original-content", File.ReadAllText(targetPath));
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                {
                    File.SetAttributes(targetPath, FileAttributes.Normal);
                }
                else if (originalDirectoryMode is { } mode)
                {
                    File.SetUnixFileMode(workspace, mode);
                }
            }
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task GenerateOutputPreservesAndHardensUnixPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("POSIX file modes are Unix-only.");
            return;
        }

        var workspace = NewWorkspace(out var configPath);
        try
        {
            var newPath = Path.Combine(workspace, "new.gitconfig");
            var existingPath = Path.Combine(workspace, "existing.gitconfig");
            File.WriteAllText(existingPath, "original");
            File.SetUnixFileMode(existingPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                new FakeGitHubAppClientFactory()
            );

            Assert.Equal(
                0,
                await dispatcher.RunAsync(["generate", "-config", configPath, "-output", newPath])
            );
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(newPath)
            );

            Assert.Equal(
                0,
                await dispatcher.RunAsync([
                    "generate",
                    "-config",
                    configPath,
                    "-output",
                    existingPath,
                ])
            );
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(existingPath)
            );
        }
        finally
        {
            Directory.Delete(workspace, true);
        }
    }

    [Fact]
    public async Task FlagsWithoutCommandFailWhenNotPiped()
    {
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            new StringWriter(),
            error,
            new StringReader(""),
            inputRedirected: false,
            new FakeGitHubAppClientFactory()
        );
        var code = await dispatcher.RunAsync(["-config", "missing.json"]);
        Assert.Equal(1, code);
        Assert.Contains("usage:", error.ToString());
    }

    [Fact]
    public async Task FlagsBeforeGhExplainEnvVar()
    {
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            new StringWriter(),
            error,
            new StringReader(""),
            inputRedirected: false,
            new FakeGitHubAppClientFactory()
        );
        var code = await dispatcher.RunAsync(["-config", "missing.json", "gh", "repo", "view"]);
        Assert.Equal(1, code);
        Assert.Contains("GH_APP_CONFIG", error.ToString());
    }

    [Fact]
    public async Task CredentialRejectsGenerateOnlyFlagsOnGet()
    {
        var error = new StringWriter();
        var dispatcher = TestFiles.CreateDispatcher(
            new StringWriter(),
            error,
            new StringReader(""),
            inputRedirected: false,
            new FakeGitHubAppClientFactory()
        );
        var code = await dispatcher.RunAsync(["credential", "get", "-output", "out.gitconfig"]);
        Assert.Equal(1, code);
        Assert.Contains("-output", error.ToString());
    }

    [Fact]
    public async Task GhOrgCacheHitSkipsInstallationLookup()
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"gh-app-cs-org-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var previousConfig = Environment.GetEnvironmentVariable("GH_APP_CONFIG");
        try
        {
            var keyPath = TestKeys.WriteKeyFile(workspace);
            var configPath = TestFiles.WriteConfig(
                workspace,
                keyPath,
                installationId: null,
                organization: "Acme"
            );
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", configPath);

            var factory = new FakeGitHubAppClientFactory();
            var cache = new FakeGitCredentialCache
            {
                Value = new CachedCredential("ghs_org_cached", DateTimeOffset.UtcNow.AddHours(1)),
            };
            var gh = new FakeGhCliRunner();
            var dispatcher = TestFiles.CreateDispatcher(
                new StringWriter(),
                new StringWriter(),
                new StringReader(""),
                inputRedirected: false,
                factory,
                credentialCache: cache,
                ghCli: gh
            );

            var code = await dispatcher.RunAsync(["gh", "api", "rate_limit"]);
            Assert.Equal(0, code);
            Assert.Equal("gh-app/123/org/acme", cache.LastKey);
            Assert.Equal("ghs_org_cached", gh.LastToken);
            Assert.Null(factory.LastSettings);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_APP_CONFIG", previousConfig);
            Directory.Delete(workspace, true);
        }
    }

    private static string NewWorkspace(out string configPath)
    {
        var workspace = Path.Combine(Path.GetTempPath(), $"gh-app-cs-dispatch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var keyPath = TestKeys.WriteKeyFile(workspace);
        configPath = TestFiles.WriteConfig(workspace, keyPath);
        return workspace;
    }
}
