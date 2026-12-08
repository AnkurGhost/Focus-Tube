using System.Text.RegularExpressions;

namespace QuietTube.Core;

/// <summary>
/// Accepts one YouTube video URL and converts it to a canonical watch URL.
/// Playlist parameters are deliberately discarded so the app only loads
/// the single video explicitly supplied by the user.
/// </summary>
public static partial class YouTubeUrl
{
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be"
    };

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    public static bool TryNormalize(string? raw, out string normalizedUrl, out string error)
    {
        normalizedUrl = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Paste a YouTube video URL first.";
            return false;
        }

        var input = raw.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            // Be helpful when a user pastes youtube.com/... without a scheme.
            if (!Uri.TryCreate("https://" + input, UriKind.Absolute, out uri))
            {
                error = "That does not look like a valid YouTube URL.";
                return false;
            }
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            error = "Only HTTP or HTTPS YouTube links are supported.";
            return false;
        }

        if (!AllowedHosts.Contains(uri.IdnHost))
        {
            error = "Please enter a link from youtube.com or youtu.be.";
            return false;
        }

        string? videoId = null;
        var path = uri.AbsolutePath.Trim('/');

        if (uri.IdnHost.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            videoId = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        else if (path.Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            videoId = ReadQueryParameter(uri.Query, "v");
        }
        else
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                (parts[0].Equals("shorts", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("live", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("embed", StringComparison.OrdinalIgnoreCase)))
            {
                videoId = parts[1];
            }
        }

        if (string.IsNullOrWhiteSpace(videoId) || !VideoIdRegex().IsMatch(videoId))
        {
            error = "The link does not contain a valid YouTube video ID. Supported links include watch, youtu.be, and Shorts URLs.";
            return false;
        }

        normalizedUrl = $"https://www.youtube.com/watch?v={videoId}";
        return true;
    }

    private static string? ReadQueryParameter(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(parts[1].Replace('+', ' '));
            }
        }

        return null;
    }
}
