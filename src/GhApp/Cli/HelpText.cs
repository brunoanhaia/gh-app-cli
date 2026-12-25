namespace GhApp.Cli;

internal static class HelpText
{
    public const string General = """
gh-app - local GitHub App for commits and push

Usage:
  gh-app init [flags]
  gh-app install [flags]
  gh-app identity [--verify] [flags]
  gh-app token [flags]
  gh-app credential [flags] get|store|erase|generate
  gh-app get|store|erase
  gh-app generate [flags]
  gh-app setup [flags] <repo>
  gh-app gh [gh args...]
  gh-app version [--verbose]
  gh-app help

Common flags:
  -config PATH          JSON configuration file
  -appId ID             GitHub App ID
  -installationId ID    installation ID
  -organization ORG     organization used to discover the installation
  -privateKeyFile PATH  private key path
  -username NAME        credential username (default x-access-token)
  -domain DOMAIN        GitHub Enterprise domain (default github.com)

generate flags:
  -output PATH          write the gitconfig as UTF-8 (avoids the PowerShell BOM)
  -helper-name NAME     gh-app binary name/path used in the generated helper
  -include-user         add a [user] section with the bot identity

gh:
  Arguments after gh are forwarded unchanged. Use GH_APP_CONFIG to select a
  configuration file; gh-app flags are not parsed in this mode.

Examples:
  gh-app init --app-id 123456 --installation-id 12345678 --key ~/private-key.pem
  gh-app install --app-id 123456 --installation-id 12345678 --key ~/private-key.pem
  gh-app identity --verify
  gh-app generate -output gh-app.gitconfig
  gh-app setup --config config.json C:\workspace\repos\my-repo
  gh-app gh repo view owner/repo
""";

    public const string Identity = """
Usage: gh-app identity [--verify] [flags]

Prints the bot identity as JSON. With --verify, it also creates an installation
token and counts the repositories visible to the installation. The token is not
printed.
""";

    public const string Token = """
Usage: gh-app token [flags]

Prints only the installation token, without a newline. Use with care: any
redirection may write the token to disk.
""";

    public const string Credential = """
Usage: gh-app credential [flags] get|store|erase|generate

  get       reads the request from stdin and returns username/password
  store     no-op
  erase     no-op
  generate  alias for gh-app generate

Direct custom-helper form: gh-app get|store|erase.
Unknown helper operations are ignored.

Flags: common flags, plus -output, -helper-name, and -include-user.
""";

    public const string Generate = """
Usage: gh-app generate [flags]

Generates a gitconfig with one helper per installation, useHttpPath, a 43200 s
cache, and an SSH -> HTTPS redirect. Use -output PATH to write UTF-8 without a
BOM. Use -include-user to add a [user] section with the bot identity.
""";

    public const string Setup = """
Usage: gh-app setup [flags] <repo>

Configures user.name/user.email and the credential helper only in the specified
repository. Requires an HTTPS origin remote and validates the exact repository
in the installation. It does not commit or push.
""";

    public const string Version = """
Usage: gh-app version [--verbose]
""";

    public const string Init = """
Usage: gh-app init [flags]

Configures gh-app without copying the binary (ideal when installed via
dotnet tool install -g gh-app or a package manager). Copies the private key
with mode 0600 (on Unix) unless --no-copy-key is passed, and writes config.json
atomically with mode 0600.

Flags:
  --config-dir DIR       config directory
                         (default: $XDG_CONFIG_HOME/gh-app or ~/.config/gh-app, %AppData%\gh-app)
  --app-id ID            GitHub App ID (alias: -appId)
  --installation-id ID   installation ID (alias: -installationId)
  --organization ORG     organization used to discover the installation
  --key PATH             source private key .pem (alias: -privateKeyFile)
  --no-copy-key          reference the key path directly instead of copying it
  --domain DOMAIN        GitHub domain (default: github.com)
  --username NAME        credential username (default: x-access-token)
  --repo PATH            run repository setup after configuration
  --global-helper        configure credential.https://<domain>.helper=gh-app globally
  --verify               verify installation and bot identity after configuration
  --force                overwrite existing config/key (creates a config backup first)
""";

    public const string Install = """
Usage: gh-app install [flags]

Self-installs the gh-app binary, copies the private key with mode 0600 (on
Unix) unless --no-copy-key is passed, and writes config.json atomically without
requiring any external script or sudo. Prompts for missing App ID,
installation/organization, or key when stdin is interactive.

Flags:
  --binary PATH          source binary to install (default: current executable)
  --prefix DIR           binary install directory
                         (default: ~/.local/bin on Unix, %LocalAppData%\gh-app\bin on Windows)
  --config-dir DIR       config directory
                         (default: $XDG_CONFIG_HOME/gh-app or ~/.config/gh-app, %AppData%\gh-app)
  --app-id ID            GitHub App ID (alias: -appId)
  --installation-id ID   installation ID (alias: -installationId)
  --organization ORG     organization used to discover the installation
  --key PATH             source private key .pem (alias: -privateKeyFile)
  --no-copy-key          reference the key path directly instead of copying it
  --domain DOMAIN        GitHub domain (default: github.com)
  --username NAME        credential username (default: x-access-token)
  --repo PATH            run repository setup after install
  --global-helper        configure credential.https://<domain>.helper=gh-app globally
  --verify               verify installation and bot identity after install
  --force                overwrite existing config/key (creates a config backup first)
""";
}
