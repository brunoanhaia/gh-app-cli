using System.Text.Json;

namespace GhApp.Tests;

public sealed class InstallTests
{
    [Fact]
    public async Task InstallsBinaryKeyAndConfigNonInteractively()
    {
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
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
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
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
        var root = InstallTestSupport.NewTempDir();
        try
        {
            var sourceBinary = InstallTestSupport.CreateFakeBinary(root);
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
        var root = InstallTestSupport.NewTempDir();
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
}
