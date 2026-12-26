namespace DownloadMaster.Services;

/// <summary>What an Instagram link points at, and the page the browser extension reads it from.</summary>
/// <param name="Username">Profile or story owner; null for a post and for a highlight link, which do not name it.</param>
/// <param name="Code">Short code of a post or reel.</param>
/// <param name="Section">Only this part counts: "stories" or "highlight:id"; null for a profile or post.</param>
/// <param name="StoryPk">Only this story of the owner's.</param>
public sealed record InstagramTarget(string? Username, string? Code, string? Section, string? StoryPk, string PageUrl)
{
    public bool IsProfile => Username is not null && Section is null;

    /// <summary>For messages: @name, or the short code of a post.</summary>
    public string Label => Username is not null ? "@" + Username : Code ?? "Instagram";

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "reel", "reels", "stories", "tv", "explore", "accounts", "direct", "about", "legal", "privacy", "developer"
    };

    public static InstagramTarget? Parse(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || !(uri.IdnHost.Equals("instagram.com", StringComparison.OrdinalIgnoreCase)
                || uri.IdnHost.EndsWith(".instagram.com", StringComparison.OrdinalIgnoreCase)))
            return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        const string site = "https://www.instagram.com/";
        if (parts is ["stories", "highlights", var highlight, ..])
            return IsNumber(highlight) ? new InstagramTarget(null, null, $"highlight:{highlight}", null, $"{site}stories/highlights/{highlight}/") : null;
        if (parts is ["stories", var owner, ..])
        {
            var pk = parts.Length > 2 && IsNumber(parts[2]) ? parts[2] : null;
            return IsName(owner) ? new InstagramTarget(owner, null, "stories", pk, $"{site}stories/{owner}/{(pk is null ? "" : pk + "/")}") : null;
        }

        // /p/CODE/, /reel/CODE/ and the newer /name/p/CODE/, /name/reel/CODE/
        var kind = parts.Length > 0 && Reserved.Contains(parts[0]) ? 0 : 1;
        if (parts.Length > kind + 1 && parts[kind].ToLowerInvariant() is "p" or "reel" or "reels" or "tv")
            return IsCode(parts[kind + 1]) ? new InstagramTarget(null, parts[kind + 1], null, null, $"{site}p/{parts[kind + 1]}/") : null;

        return parts.Length == 1 && IsName(parts[0]) ? new InstagramTarget(parts[0], null, null, null, $"{site}{parts[0]}/") : null;
    }

    private static bool IsNumber(string text) => text.Length is > 0 and <= 30 && text.All(char.IsAsciiDigit);

    private static bool IsCode(string text) => text.Length is > 0 and <= 64 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static bool IsName(string text) =>
        text.Length is > 0 and <= 60 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.') && text.Any(c => c != '.') && !Reserved.Contains(text);
}
