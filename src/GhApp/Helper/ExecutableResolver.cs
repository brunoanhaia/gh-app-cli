using System.Reflection;
using System.Text;
using GhApp.Support;

namespace GhApp.Helper;

internal sealed class ExecutableResolver : IExecutableResolver
{
    public IReadOnlyList<string> DefaultPrefix()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var resolved = ResolveSymlink(processPath);
            var fileName = Path.GetFileName(resolved);
            if (
                string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase)
            )
            {
                var assemblyName = Assembly.GetEntryAssembly()?.GetName().Name;
                if (!string.IsNullOrWhiteSpace(assemblyName))
                {
                    var assemblyPath = Path.Combine(
                        AppContext.BaseDirectory,
                        assemblyName + ".dll"
                    );
                    return [resolved, assemblyPath];
                }
            }
            return [resolved];
        }

        var baseDirectory = AppContext.BaseDirectory;
        var binaryName = OperatingSystem.IsWindows() ? "gh-app.exe" : "gh-app";
        return [Path.Combine(baseDirectory, binaryName)];
    }

    public IReadOnlyList<string> FromHelperName(string? helperName)
    {
        helperName = helperName?.Trim() ?? "";
        if (helperName.Length == 0)
        {
            return DefaultPrefix();
        }
        if (helperName.Contains('\r') || helperName.Contains('\n'))
        {
            throw new GhAppException("helper name contains a newline");
        }
        // Preserve a single executable path that contains spaces.
        if (!ContainsUnquotedWhitespace(helperName) || File.Exists(helperName))
        {
            return [helperName];
        }
        return SplitCommand(helperName);
    }

    private static bool ContainsUnquotedWhitespace(string value)
    {
        return value.Any(char.IsWhiteSpace);
    }

    private static IReadOnlyList<string> SplitCommand(string value)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (quote is { } q)
            {
                if (ch == q)
                {
                    quote = null;
                }
                else if (ch == '\\' && q == '"' && i + 1 < value.Length)
                {
                    current.Append(value[++i]);
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch is '\'' or '"')
            {
                quote = ch;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (quote is not null)
        {
            throw new GhAppException($"unclosed quote in helper name: {value}");
        }
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        return tokens;
    }

    private static string ResolveSymlink(string path)
    {
        try
        {
            var target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? path;
        }
        catch
        {
            return path;
        }
    }
}
