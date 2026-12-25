using GhApp.GitHub;

namespace GhApp.Credential;

internal sealed class CredentialRequest : Dictionary<string, string>
{
    public CredentialRequest()
        : base(StringComparer.Ordinal) { }
}

internal static class CredentialProtocol
{
    private static readonly char[] InvalidHostChars =
    [
        '/',
        '\\',
        '?',
        '#',
        '@',
        ' ',
        '\t',
        '\r',
        '\n',
    ];

    public static CredentialRequest Parse(TextReader reader)
    {
        var request = new CredentialRequest();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.TrimEnd('\r');
            if (line.Length == 0)
            {
                if (request.Count > 0)
                {
                    // A blank line terminates a Git credential protocol message.
                    break;
                }
                continue;
            }
            var separator = line.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            request[key] = value;
        }
        return request;
    }

    // Prevent returning a GitHub token to another host.
    public static bool Allowed(CredentialRequest request, string domain)
    {
        domain = DomainInfo.Normalize(domain);
        if (domain.Length == 0)
        {
            domain = "github.com";
        }

        var protocol = Get(request, "protocol").ToLowerInvariant();
        if (protocol.Length > 0 && protocol != "https")
        {
            return false;
        }

        var host = Get(request, "host");
        var rawUrl = Get(request, "url");
        string? urlHost = null;
        if (rawUrl.Length > 0)
        {
            if (!TryExtractHttpsHost(rawUrl, out var parsedHost))
            {
                return false;
            }
            urlHost = parsedHost;
        }

        if (host.Length == 0 && urlHost is null)
        {
            // Fail closed when the request does not identify a target host.
            return false;
        }

        if (host.Length == 0)
        {
            host = urlHost!;
        }
        else if (urlHost is not null && !HostsMatch(host, urlHost))
        {
            return false;
        }

        return HostMatchesDomain(host, domain);
    }

    private static bool TryExtractHttpsHost(string rawUrl, out string host)
    {
        host = "";
        if (
            !Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed)
            || !string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo)
        )
        {
            return false;
        }

        host = parsed.IsDefaultPort ? parsed.Host : $"{parsed.Host}:{parsed.Port}";
        return true;
    }

    private static bool HostsMatch(string left, string right)
    {
        if (!TryNormalizeHost(left, out var leftUri) || !TryNormalizeHost(right, out var rightUri))
        {
            return false;
        }

        return string.Equals(leftUri.Host, rightUri.Host, StringComparison.OrdinalIgnoreCase)
            && leftUri.Port == rightUri.Port;
    }

    private static bool HostMatchesDomain(string host, string domain)
    {
        host = host.ToLowerInvariant();
        if (host == domain)
        {
            return true;
        }
        if (!TryNormalizeHost(host, out var hostUri))
        {
            return false;
        }

        var hostWithPort = $"{hostUri.Host}:{hostUri.Port}";
        if (hostWithPort == domain)
        {
            return true;
        }

        // A domain without a port (github.com) may only receive a token on port 443.
        return string.Equals(hostUri.Host, domain, StringComparison.OrdinalIgnoreCase)
            && hostUri.Port == 443;
    }

    private static bool TryNormalizeHost(string host, out Uri uri)
    {
        uri = null!;
        if (host.IndexOfAny(InvalidHostChars) >= 0)
        {
            return false;
        }

        return Uri.TryCreate("https://" + host, UriKind.Absolute, out uri!)
            && !string.IsNullOrWhiteSpace(uri.Host)
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath == "/"
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
    }

    public static void WriteGet(
        TextWriter writer,
        string username,
        string token,
        DateTimeOffset expires
    )
    {
        username = Sanitize(username);
        token = Sanitize(token);
        if (expires == default)
        {
            expires = DateTimeOffset.UtcNow.AddHours(1);
        }
        writer.Write(
            $"username={username}\npassword={token}\npassword_expiry_utc={expires.ToUnixTimeSeconds()}\n"
        );
        writer.Flush();
    }

    public static void WriteQuit(TextWriter writer)
    {
        writer.Write("quit=1\n");
        writer.Flush();
    }

    private static string Get(CredentialRequest request, string key)
    {
        return request.TryGetValue(key, out var value) ? value.Trim() : "";
    }

    private static string Sanitize(string value)
    {
        return value.Replace('\r', ' ').Replace('\n', ' ');
    }
}
