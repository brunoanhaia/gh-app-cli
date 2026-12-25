using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhApp.Config;
using GhApp.Credential;
using GhApp.Install;
using GhApp.Services;
using GhApp.Settings;
using GhApp.Support;

namespace GhApp.Cli;

internal sealed class CommandDispatcher
{
    private static readonly JsonSerializerOptions IdentityJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly TextReader _in;
    private readonly bool _inputRedirected;
    private readonly IGhAppService _service;
    private readonly IGitCredentialCache _credentialCache;
    private readonly IGhCliRunner _ghCli;
    private readonly IAppInstaller _installer;

    public CommandDispatcher(
        ConsoleContext console,
        IGhAppService service,
        IGitCredentialCache credentialCache,
        IGhCliRunner ghCli,
        IAppInstaller installer
    )
    {
        _out = console.Out;
        _error = console.Error;
        _in = console.In;
        _inputRedirected = console.InputRedirected;
        _service = service;
        _credentialCache = credentialCache;
        _ghCli = ghCli;
        _installer = installer;
    }

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            _error.Write(HelpText.General);
            return 1;
        }

        try
        {
            switch (args[0])
            {
                case "help":
                    return RunHelp(args.Skip(1).ToArray());
                case "-h":
                case "--help":
                    _out.Write(HelpText.General);
                    return 0;
                case "version":
                case "-version":
                case "--version":
                case "-v":
                    return await RunVersionAsync(args.Skip(1).ToArray());
                case "identity":
                    return await RunIdentityAsync(args.Skip(1).ToArray());
                case "token":
                    return await RunTokenAsync(args.Skip(1).ToArray());
                case "credential":
                    return await RunCredentialAsync(args.Skip(1).ToArray(), helperMode: false);
                case "get":
                case "store":
                case "erase":
                    // Git appends the operation to a custom helper command.
                    return await RunCredentialAsync(args, helperMode: true);
                case "generate":
                    return await RunGenerateAsync(args.Skip(1).ToArray());
                case "setup":
                    return await RunSetupAsync(args.Skip(1).ToArray());
                case "init":
                    return await RunInstallAsync(args.Skip(1).ToArray(), copyBinary: false);
                case "install":
                    return await RunInstallAsync(args.Skip(1).ToArray(), copyBinary: true);
                case "gh":
                    return await RunGhAsync(args.Skip(1).ToArray());
            }

            if (args[0].StartsWith("-", StringComparison.Ordinal))
            {
                return await RunCredentialAsync(args, helperMode: true);
            }

            if (_inputRedirected)
            {
                // Git invokes a helper with an operation argument and a pipe on
                // stdin. Unknown operations must be ignored for compatibility.
                return await RunCredentialAsync(args, helperMode: true);
            }

            _error.WriteLine($"unknown command: {args[0]}");
            _error.WriteLine();
            _error.Write(HelpText.General);
            return 1;
        }
        catch (GhAppException ex)
        {
            _error.WriteLine(ex.Message);
            return 1;
        }
        catch (HttpRequestException ex)
        {
            _error.WriteLine($"network error: {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            _error.WriteLine("operation canceled or timed out");
            return 1;
        }
        catch (Exception ex)
        {
            _error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private int RunHelp(string[] args)
    {
        if (args.Length == 0)
        {
            _out.Write(HelpText.General);
            return 0;
        }

        var text = args[0] switch
        {
            "init" => HelpText.Init,
            "install" => HelpText.Install,
            "identity" => HelpText.Identity,
            "token" => HelpText.Token,
            "credential" => HelpText.Credential,
            "generate" => HelpText.Generate,
            "setup" => HelpText.Setup,
            "version" => HelpText.Version,
            _ => null,
        };
        if (text is null)
        {
            _error.WriteLine($"unknown command: {args[0]}");
            _error.WriteLine();
            _error.Write(HelpText.General);
            return 1;
        }
        _out.Write(text);
        return 0;
    }

    private Task<int> RunVersionAsync(string[] args)
    {
        var parsed = CliParser.Parse(args, NoValueFlags(), BoolFlags("verbose"));
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Version);
            return Task.FromResult(0);
        }
        if (parsed.Positionals.Count != 0)
        {
            _error.WriteLine("usage: gh-app version [--verbose]");
            return Task.FromResult(1);
        }

        _out.WriteLine($"gh-app {VersionInfo.Version}");
        if (parsed.Bool("verbose"))
        {
            _out.WriteLine($"dotnet\t{VersionInfo.Framework}");
            _out.WriteLine($"os\t{VersionInfo.OS}");
            _out.WriteLine($"arch\t{VersionInfo.Architecture}");
        }
        return Task.FromResult(0);
    }

    private async Task<int> RunIdentityAsync(string[] args)
    {
        var parsed = CliParser.Parse(args, ValueFlags(), BoolFlags("verify"));
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Identity);
            return 0;
        }
        if (parsed.Positionals.Count != 0)
        {
            _error.WriteLine("usage: gh-app identity [--verify] [flags]");
            return 1;
        }

        var settings = Resolve(parsed);
        try
        {
            settings.ValidateAuth();
            var verify = parsed.Bool("verify");
            if (verify)
            {
                settings.ValidateInstallation();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var identity = await _service.GetIdentityAsync(settings, verify, cts.Token);
            var json = JsonSerializer.Serialize(identity, IdentityJsonOptions);
            _out.Write(json);
            _out.Flush();
            return 0;
        }
        finally
        {
            settings.ClearPrivateKey();
        }
    }

    private async Task<int> RunTokenAsync(string[] args)
    {
        var parsed = CliParser.Parse(args, ValueFlags(), NoValueFlags());
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Token);
            return 0;
        }
        if (parsed.Positionals.Count != 0)
        {
            _error.WriteLine("usage: gh-app token [flags]");
            return 1;
        }

        var settings = Resolve(parsed);
        try
        {
            settings.ValidateAuth();
            settings.ValidateInstallation();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = await _service.GetTokenAsync(settings, cts.Token);
            _out.Write(token.Token);
            _out.Flush();
            return 0;
        }
        finally
        {
            settings.ClearPrivateKey();
        }
    }

    private async Task<int> RunGhAsync(string[] args)
    {
        var settings = Resolve(
            new ParsedArgs(new Dictionary<string, string?>(StringComparer.Ordinal), [], false)
        );
        string token;
        try
        {
            settings.ValidateAuth();
            settings.ValidateInstallation();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var tokenResult = await _service.GetOrRefreshGhTokenAsync(
                settings,
                _credentialCache,
                cts.Token
            );
            foreach (var warning in tokenResult.Warnings)
            {
                _error.WriteLine(warning);
            }
            token = tokenResult.Token;
        }
        finally
        {
            settings.ClearPrivateKey();
        }

        return await _ghCli.RunAsync(settings, token, args);
    }

    private async Task<int> RunCredentialAsync(string[] args, bool helperMode)
    {
        var parsed = CliParser.Parse(
            args,
            ValueFlags("helper-name", "output"),
            BoolFlags("include-user")
        );
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Credential);
            return 0;
        }
        if (parsed.Positionals.Count != 1)
        {
            if (parsed.Positionals.Count > 1 && parsed.Positionals[0] == "gh")
            {
                _error.WriteLine(
                    "gh-app flags are not supported before gh; use GH_APP_CONFIG instead"
                );
                return 1;
            }
            if (helperMode && (_inputRedirected || parsed.Positionals.Count > 1))
            {
                return 0;
            }
            _error.WriteLine("usage: gh-app credential [flags] get|store|erase|generate");
            return 1;
        }

        var operation = parsed.Positionals[0];
        if (!helperMode && operation != "generate")
        {
            foreach (var flag in new[] { "helper-name", "output", "include-user" })
            {
                if (parsed.IsSet(flag))
                {
                    _error.WriteLine($"flag -{flag} is only valid with generate");
                    return 1;
                }
            }
        }

        switch (operation)
        {
            case "store":
            case "erase":
                if (_inputRedirected)
                {
                    // Drain the request so Git does not receive EPIPE.
                    _in.ReadToEnd();
                }
                return 0;
            case "generate":
                if (helperMode)
                {
                    return 0;
                }
                return await GenerateCoreAsync(parsed);
            case "get":
                return await CredentialGetAsync(parsed);
            default:
                if (helperMode)
                {
                    // Git custom helpers must ignore unsupported operations.
                    return 0;
                }
                _error.WriteLine($"unknown operation: {operation}");
                return 1;
        }
    }

    private async Task<int> CredentialGetAsync(ParsedArgs parsed)
    {
        AppSettings? settings = null;
        try
        {
            CredentialRequest? request = _inputRedirected ? CredentialProtocol.Parse(_in) : null;
            settings = Resolve(parsed);
            if (request is not null && !CredentialProtocol.Allowed(request, settings.Domain))
            {
                return 0;
            }

            settings.ValidateAuth();
            settings.ValidateInstallation();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = await _service.GetTokenAsync(settings, cts.Token);
            CredentialProtocol.WriteGet(_out, settings.Username, token.Token, token.ExpiresAt);
            return 0;
        }
        catch (GhAppException ex)
        {
            CredentialProtocol.WriteQuit(_out);
            _error.WriteLine(ex.Message);
            return 1;
        }
        catch (HttpRequestException ex)
        {
            CredentialProtocol.WriteQuit(_out);
            _error.WriteLine($"network error: {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            CredentialProtocol.WriteQuit(_out);
            _error.WriteLine("operation canceled or timed out");
            return 1;
        }
        catch (Exception ex)
        {
            CredentialProtocol.WriteQuit(_out);
            _error.WriteLine($"error: {ex.Message}");
            return 1;
        }
        finally
        {
            settings?.ClearPrivateKey();
        }
    }

    private async Task<int> RunGenerateAsync(string[] args)
    {
        var parsed = CliParser.Parse(
            args,
            ValueFlags("helper-name", "output"),
            BoolFlags("include-user")
        );
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Generate);
            return 0;
        }
        if (parsed.Positionals.Count != 0)
        {
            _error.WriteLine("usage: gh-app generate [flags]");
            return 1;
        }
        return await GenerateCoreAsync(parsed);
    }

    private async Task<int> GenerateCoreAsync(ParsedArgs parsed)
    {
        var settings = Resolve(parsed);
        GeneratedConfig generated;
        try
        {
            settings.ValidateAuth();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var helperName = parsed.IsSet("helper-name") ? parsed.Value("helper-name") : null;
            var includeUser = parsed.Bool("include-user");
            generated = await _service.GenerateConfigAsync(
                settings,
                helperName,
                includeUser,
                cts.Token
            );
        }
        finally
        {
            settings.ClearPrivateKey();
        }

        var output = (parsed.Value("output") ?? "").Trim();
        if (output.Length == 0)
        {
            _out.Write(generated.Content);
            _out.Flush();
            return 0;
        }

        var path = Path.GetFullPath(PathExpander.ExpandHome(output));
        AtomicFile.WriteText(
            path,
            generated.Content,
            UnixFileMode.UserRead | UnixFileMode.UserWrite
        );

        _error.WriteLine($"config written to {path}");
        return 0;
    }

    private async Task<int> RunInstallAsync(string[] args, bool copyBinary)
    {
        var valueFlags = copyBinary
            ? ValueFlags(
                "binary",
                "prefix",
                "config-dir",
                "app-id",
                "installation-id",
                "key",
                "repo"
            )
            : ValueFlags("config-dir", "app-id", "installation-id", "key", "repo");
        var parsed = CliParser.Parse(
            args,
            valueFlags,
            BoolFlags("global-helper", "verify", "force", "no-copy-key")
        );
        if (parsed.HelpRequested)
        {
            _out.Write(copyBinary ? HelpText.Install : HelpText.Init);
            return 0;
        }
        var command = copyBinary ? "install" : "init";
        if (parsed.Positionals.Count != 0)
        {
            _error.WriteLine($"usage: gh-app {command} [flags]");
            return 1;
        }
        if (parsed.IsSet("config"))
        {
            _error.WriteLine($"gh-app {command} takes --config-dir, not -config");
            return 1;
        }

        var options = new InstallOptions(
            BinaryPath: parsed.Value("binary"),
            PrefixDir: parsed.Value("prefix"),
            ConfigDir: parsed.Value("config-dir"),
            AppId: FirstSet(parsed, "app-id", "appId"),
            InstallationId: FirstSet(parsed, "installation-id", "installationId"),
            Organization: parsed.Value("organization"),
            KeySourcePath: FirstSet(parsed, "key", "privateKeyFile"),
            Domain: parsed.Value("domain"),
            Username: parsed.Value("username"),
            RepoPath: parsed.Value("repo"),
            GlobalHelper: parsed.Bool("global-helper"),
            Verify: parsed.Bool("verify"),
            Force: parsed.Bool("force"),
            CopyBinary: copyBinary,
            CopyKey: !parsed.Bool("no-copy-key")
        );

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var result = await _installer.InstallAsync(options, cts.Token);
        WriteInstallSummary(result);
        return 0;
    }

    private void WriteInstallSummary(InstallResult result)
    {
        WriteInstallEvents(result);
        WriteInstalledPaths(result);
        WritePostInstallHints(result);
    }

    private void WriteInstallEvents(InstallResult result)
    {
        if (result.BackupConfigPath is not null)
        {
            _out.WriteLine($"Backed up existing config to {result.BackupConfigPath}");
        }
        if (result.GlobalCredentialKey is not null)
        {
            _out.WriteLine(
                $"Configured global {result.GlobalCredentialKey}={result.GlobalCredentialHelper} (other hosts preserved)."
            );
            if (!result.PrefixInPath && result.GlobalCredentialHelper == "gh-app")
            {
                _out.WriteLine(
                    $"warning: add {result.PrefixDir} to PATH before running git so git-credential-gh-app can be found."
                );
            }
        }
        if (result.Setup is { } setup)
        {
            WriteSetupSummary(setup);
        }
        if (result.Identity is { } identity)
        {
            _out.WriteLine(JsonSerializer.Serialize(identity, IdentityJsonOptions));
        }
    }

    private void WriteInstalledPaths(InstallResult result)
    {
        _out.WriteLine();
        _out.WriteLine(result.BinaryPath is not null ? "Installed:" : "Configured:");
        if (result.BinaryPath is not null)
        {
            _out.WriteLine($"  binary: {result.BinaryPath}");
        }
        if (result.AliasPath is not null)
        {
            _out.WriteLine($"  alias : {result.AliasPath}");
        }
        _out.WriteLine($"  config: {result.ConfigPath}");
        _out.WriteLine($"  key   : {result.KeyPath}");
    }

    private void WritePostInstallHints(InstallResult result)
    {
        if (result.CopiedKeySourcePath is not null)
        {
            _out.WriteLine();
            _out.WriteLine(
                $"Note: private key was copied; consider removing the original at {result.CopiedKeySourcePath}."
            );
        }
        if (result.PrefixDir is not null && !result.PrefixInPath)
        {
            WritePathHint(result.PrefixDir);
        }
        var invocation = result.BinaryPath is not null ? $"\"{result.BinaryPath}\"" : "gh-app";
        _out.WriteLine();
        _out.WriteLine("Next steps:");
        _out.WriteLine($"  {invocation} identity -config \"{result.ConfigPath}\" --verify");
        _out.WriteLine($"  {invocation} setup -config \"{result.ConfigPath}\" <repo>");
    }

    private void WritePathHint(string prefixDir)
    {
        _out.WriteLine();
        _out.WriteLine("Add the binary directory to PATH:");
        if (OperatingSystem.IsWindows())
        {
            _out.WriteLine(
                $"  [Environment]::SetEnvironmentVariable(\"PATH\", \"{prefixDir};\" + [Environment]::GetEnvironmentVariable(\"PATH\", \"User\"), \"User\")"
            );
            return;
        }
        _out.WriteLine($"  export PATH=\"{prefixDir}:$PATH\"");
    }

    private static string? FirstSet(ParsedArgs parsed, string primary, string alias)
    {
        return parsed.IsSet(primary) ? parsed.Value(primary) : parsed.Value(alias);
    }

    private async Task<int> RunSetupAsync(string[] args)
    {
        var parsed = CliParser.Parse(args, ValueFlags(), NoValueFlags());
        if (parsed.HelpRequested)
        {
            _out.Write(HelpText.Setup);
            return 0;
        }
        if (parsed.Positionals.Count != 1)
        {
            _error.WriteLine("usage: gh-app setup [flags] <repo>");
            return 1;
        }

        var settings = Resolve(parsed);
        SetupResult result;
        try
        {
            settings.ValidateAuth();
            settings.ValidateInstallation();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            result = await _service.SetupRepositoryAsync(
                settings,
                parsed.Positionals[0],
                cts.Token
            );
        }
        finally
        {
            settings.ClearPrivateKey();
        }
        WriteSetupSummary(result);
        return 0;
    }

    private void WriteSetupSummary(SetupResult result)
    {
        _out.WriteLine();
        _out.WriteLine($"Repository configured: {result.Repository}");
        _out.WriteLine($"  app       : {result.Identity.Slug}");
        _out.WriteLine($"  user.name : {result.Identity.Login}");
        _out.WriteLine($"  user.email: {result.Identity.Email}");
        _out.WriteLine($"  repos     : {result.TotalRepositories} visible to the installation");
        _out.WriteLine($"  helper    : {result.Helper}");
        _out.WriteLine();
        _out.WriteLine("Test:");
        _out.WriteLine($"  git -C \"{result.Repository}\" commit --allow-empty -m \"bot test\"");
        _out.WriteLine(
            $"  git -C \"{result.Repository}\" log -1 --format=\"%an <%ae>%n%cn <%ce>\""
        );
        _out.WriteLine($"  git -C \"{result.Repository}\" push");
    }

    private static AppSettings Resolve(ParsedArgs parsed)
    {
        return SettingsResolver.Resolve(parsed);
    }

    private static HashSet<string> ValueFlags(params string[] extra)
    {
        var set = new HashSet<string>(CliParser.CommonValueFlags, StringComparer.Ordinal);
        foreach (var name in extra)
        {
            set.Add(name);
        }
        return set;
    }

    private static HashSet<string> BoolFlags(params string[] names)
    {
        return new HashSet<string>(names, StringComparer.Ordinal);
    }

    private static HashSet<string> NoValueFlags()
    {
        return new HashSet<string>(StringComparer.Ordinal);
    }
}
