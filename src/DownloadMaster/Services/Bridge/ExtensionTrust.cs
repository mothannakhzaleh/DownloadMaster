using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DownloadMaster.Services.Bridge;

/// <summary>
/// Which browser extensions may talk to the app. Ours are known by their id: the one in the Chrome Web Store,
/// and the copy the app sets up for "Load unpacked". Any other (Firefox gives every installation its own id, and a
/// copy loaded from another folder has another one) has to be allowed by the user once.
/// </summary>
public sealed class ExtensionTrust(Func<IEnumerable<string>> allowedByUser)
{
    public const string ChromeWebStoreId = "onpmbmmjfhephefdnallpnmhhkbdgkin";

    /// <summary>What the native messaging host sends for Firefox, which only starts it for our extension.</summary>
    public const string FirefoxNativeOrigin = "moz-extension://downloadmaster.mothannakh";

    private readonly HashSet<string> _own = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome-extension://" + ChromeWebStoreId,
        "chrome-extension://" + UnpackedExtensionId(Path.Combine(AppPaths.DataDir, "browser-extension")),
        FirefoxNativeOrigin
    };

    private readonly ConcurrentDictionary<string, bool> _asked = new(StringComparer.OrdinalIgnoreCase);

    public bool IsTrusted(string origin) =>
        _own.Contains(origin) || allowedByUser().Contains(origin, StringComparer.OrdinalIgnoreCase);

    /// <summary>True the first time for each origin, so the user is asked once per run and not on every request.</summary>
    public bool ShouldAsk(string origin) => origin.Length <= 100 && _asked.Count < 5 && _asked.TryAdd(origin, true);

    /// <summary>
    /// The id Chromium gives an unpacked extension: the first 16 bytes of the SHA-256 of its folder path,
    /// each hex digit written as a letter from a to p.
    /// </summary>
    public static string UnpackedExtensionId(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows() && path.Length > 1 && path[1] == ':')
            path = char.ToUpperInvariant(path[0]) + path[1..];
        var hash = SHA256.HashData(OperatingSystem.IsWindows() ? Encoding.Unicode.GetBytes(path) : Encoding.UTF8.GetBytes(path));
        return string.Concat(hash.Take(16).Select(b => $"{(char)('a' + (b >> 4))}{(char)('a' + (b & 15))}"));
    }
}
