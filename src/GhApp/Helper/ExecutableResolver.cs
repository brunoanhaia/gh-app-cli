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
        var index = 0;
        char? quote = null;

        while (index < value.Length)
        {
            var ch = value[index];
            if (quote is { } activeQuote)
            {
                index += ConsumeQuotedChar(value, index, activeQuote, current, out quote);
            }
            else
            {
                ConsumeUnquotedChar(ch, current, tokens, ref quote);
                index++;
            }
        }

        if (quote is not null)
        {
            throw new GhAppException($"unclosed quote in helper name: {value}");
        }
        FlushToken(current, tokens);
        return tokens;
    }

    private static int ConsumeQuotedChar(
        string value,
        int index,
        char activeQuote,
        StringBuilder current,
        out char? nextQuote
    )
    {
        var ch = value[index];
        if (ch == activeQuote)
        {
            nextQuote = null;
            return 1;
        }
        nextQuote = activeQuote;
        if (ch == '\\' && activeQuote == '"' && index + 1 < value.Length)
        {
            current.Append(value[index + 1]);
            return 2;
        }
        current.Append(ch);
        return 1;
    }

    private static void ConsumeUnquotedChar(
        char ch,
        StringBuilder current,
        List<string> tokens,
        ref char? quote
    )
    {
        if (ch is '\'' or '"')
        {
            quote = ch;
        }
        else if (char.IsWhiteSpace(ch))
        {
            FlushToken(current, tokens);
        }
        else
        {
            current.Append(ch);
        }
    }

    private static void FlushToken(StringBuilder current, List<string> tokens)
    {
        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
            current.Clear();
        }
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
