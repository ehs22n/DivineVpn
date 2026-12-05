using System.Text.RegularExpressions;

namespace DivineVpn.Core.Parsers;

public static partial class BypassInputNormalizer
{
    [GeneratedRegex(@"^[a-zA-Z0-9]([a-zA-Z0-9\-\.]*[a-zA-Z0-9])?$")]
    private static partial Regex DomainPatternRegex();

    public static (bool Valid, string NormalizedPattern, bool SuggestedSubdomains, string? Error) NormalizeDomain(string rawInput, bool includeSubdomains)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return (false, string.Empty, includeSubdomains, "Enter a domain or URL, such as example.com.");

        var s = rawInput.Trim();
        var forceSubdomains = includeSubdomains;

        // Strip scheme & path if user pasted a full URL (e.g., https://sub.example.com/login)
        if (s.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                s = uri.Host;
            }
            else
            {
                return (false, string.Empty, forceSubdomains, "Unable to extract hostname from URL.");
            }
        }
        else
        {
            // Strip any accidental path or port
            var slash = s.IndexOf('/');
            if (slash >= 0) s = s[..slash];
            var colon = s.LastIndexOf(':');
            if (colon > 0 && int.TryParse(s[(colon + 1)..], out _))
                s = s[..colon];
        }

        if (s.StartsWith("*.", StringComparison.Ordinal))
        {
            s = s[2..];
            forceSubdomains = true;
        }
        else if (s.StartsWith('.'))
        {
            s = s[1..];
            forceSubdomains = true;
        }

        s = s.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(s) || s.Length > 253 || !DomainPatternRegex().IsMatch(s))
        {
            return (false, string.Empty, forceSubdomains, "Invalid domain format. Example: example.com or app.example.com");
        }

        return (true, s, forceSubdomains, null);
    }

    public static string NormalizeProcessName(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return string.Empty;
        return Path.GetFileName(trimmed);
    }
}
