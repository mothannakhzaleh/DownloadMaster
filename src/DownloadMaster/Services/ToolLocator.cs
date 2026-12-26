using System.IO;

namespace DownloadMaster.Services;

/// <summary>
/// Finds yt-dlp, ffmpeg, ffprobe and deno on Windows, macOS and Linux.
/// Order: bundled tools folder next to the app, then PATH and common install folders
/// (Homebrew, /usr/local/bin, /usr/bin, snap). A newer yt-dlp in the data folder (see YtDlpUpdater) goes first.
/// </summary>
public static class ToolLocator
{
    public static string ExeSuffix => OperatingSystem.IsWindows() ? ".exe" : string.Empty;

    /// <summary>Bundled tools folder copied next to the app on build/publish.</summary>
    public static string BundledToolsDir => Path.Combine(AppContext.BaseDirectory, "tools");

    public static string BundledFfmpegDir => Path.Combine(BundledToolsDir, "ffmpeg");

    public static string BundledYtDlpPath => Path.Combine(BundledToolsDir, "yt-dlp" + ExeSuffix);

    private static string? _ffmpegFolder;
    private static string? _ytDlpPath;
    private static string? _ytDlpVersion;
    private static string? _jsRuntime;

    /// <summary>Where updates of yt-dlp are kept; the installation itself may be read-only or signed.</summary>
    public static string UpdatedToolsDir => Path.Combine(AppPaths.DataDir, "tools");

    public static string UpdatedYtDlpPath(string version) => Path.Combine(UpdatedToolsDir, UpdatedPrefix + version + ExeSuffix);

    private const string UpdatedPrefix = "yt-dlp-";

    /// <summary>Folder that holds both ffmpeg and ffprobe.</summary>
    public static string? FfmpegFolder => _ffmpegFolder;
    public static string? YtDlpExecutable => _ytDlpPath;
    /// <summary>
    /// Version of <see cref="YtDlpExecutable"/> when it came with DownloadMaster (the packages write it into
    /// "yt-dlp.version" next to the program) or from an update; null for any other.
    /// </summary>
    public static string? YtDlpVersion => _ytDlpVersion;

    /// <summary>From Homebrew, a package manager or somewhere on PATH: theirs to update.</summary>
    public static bool IsForeignYtDlp =>
        _ytDlpPath is not null && _ytDlpVersion is null
        && !string.Equals(Path.GetDirectoryName(_ytDlpPath), Path.GetFullPath(BundledToolsDir), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The JavaScript program yt-dlp needs for YouTube, as the value of --js-runtimes: the downloaded or bundled Deno, else an
    /// installed Deno or Node. Null when there is none, or when yt-dlp may be too old to know the option.
    /// </summary>
    public static string? JsRuntime => YtDlpUpdater.CompareVersions(_ytDlpVersion, "2025.11.12") >= 0 ? _jsRuntime : null;

    /// <summary>yt-dlp would use a JavaScript program for YouTube, but there is none (see <see cref="DenoInstaller"/>).</summary>
    public static bool LacksJsRuntime => _jsRuntime is null && YtDlpUpdater.CompareVersions(_ytDlpVersion, "2025.11.12") >= 0;

    public static string UpdatedDenoPath(string version) => Path.Combine(UpdatedToolsDir, "deno-" + version + ExeSuffix);

    /// <summary>The Deno in use when DownloadMaster downloaded it, or its Windows setup once brought it.</summary>
    public static string? OwnDeno =>
        UpdatedDenos() is [var updated, ..] ? updated
        : OperatingSystem.IsWindows() && Path.Combine(BundledToolsDir, "deno.exe") is var old && File.Exists(old) ? old
        : null;

    /// <summary>Downloaded versions, newest first.</summary>
    public static IReadOnlyList<string> UpdatedDenos()
    {
        try
        {
            return Directory.Exists(UpdatedToolsDir)
                ? Directory.GetFiles(UpdatedToolsDir, "deno-*")
                    .Select(path => (Path: path, Name: Path.GetFileName(path)["deno-".Length..]))
                    .Where(x => x.Name.EndsWith(ExeSuffix, StringComparison.OrdinalIgnoreCase) && DenoInstaller.IsVersion(x.Name[..^ExeSuffix.Length]))
                    .OrderByDescending(x => Version.Parse(x.Name[..^ExeSuffix.Length]))
                    .Select(x => x.Path)
                    .ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool HasFfmpeg => _ffmpegFolder is not null;
    public static bool HasYtDlp => _ytDlpPath is not null;

    public static string? FfmpegExePath =>
        _ffmpegFolder is null ? null : Path.Combine(_ffmpegFolder, "ffmpeg" + ExeSuffix);

    public static string? FfprobeExePath =>
        _ffmpegFolder is null ? null : Path.Combine(_ffmpegFolder, "ffprobe" + ExeSuffix);

    /// <summary>Install hint shown when a tool is missing.</summary>
    public static string InstallHint =>
        OperatingSystem.IsWindows()
            ? "Run setup-tools.bat or place ffmpeg.exe, ffprobe.exe and yt-dlp.exe in the tools folder next to DownloadMaster."
            : OperatingSystem.IsMacOS()
                ? "Install with Homebrew: brew install ffmpeg yt-dlp (or run ./setup-tools.sh)."
                : "Install with your package manager, e.g. sudo apt install ffmpeg yt-dlp (or run ./setup-tools.sh).";

    public static bool ConfigureBundled()
    {
        _ffmpegFolder = ResolveFfmpegFolder();
        (_ytDlpPath, _ytDlpVersion) = NewestYtDlp(ResolveYtDlp());
        _jsRuntime = ResolveJsRuntime();
        return _ytDlpPath is not null;
    }

    /// <summary>Downloaded versions, newest first.</summary>
    public static IReadOnlyList<(string Version, string Path)> UpdatedYtDlps()
    {
        try
        {
            return Directory.Exists(UpdatedToolsDir)
                ? Directory.GetFiles(UpdatedToolsDir, UpdatedPrefix + "*")
                    .Select(path => (Version: Path.GetFileName(path)[UpdatedPrefix.Length..], Path: path))
                    .Where(x => x.Version.EndsWith(ExeSuffix, StringComparison.OrdinalIgnoreCase))
                    .Select(x => (Version: x.Version[..^ExeSuffix.Length], x.Path))
                    .Where(x => YtDlpUpdater.IsVersion(x.Version))
                    .OrderByDescending(x => x.Version, Comparer<string>.Create(YtDlpUpdater.CompareVersions))
                    .ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>A new installation of DownloadMaster can bring a newer yt-dlp than the last update did.</summary>
    private static (string? Path, string? Version) NewestYtDlp(string? installed)
    {
        var version = installed is null ? null : ReadVersionNote(installed);
        return UpdatedYtDlps() is [var updated, ..] && YtDlpUpdater.CompareVersions(updated.Version, version) > 0
            ? (updated.Path, updated.Version)
            : (installed, version);
    }

    private static string? ReadVersionNote(string program)
    {
        try
        {
            var note = Path.Combine(Path.GetDirectoryName(program)!, "yt-dlp.version");
            var version = File.Exists(note) ? File.ReadAllText(note).Trim() : null;
            return YtDlpUpdater.IsVersion(version) ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ResolveJsRuntime()
    {
        if (UpdatedDenos() is [var updated, ..])
            return "deno:" + updated;

        var bundled = Path.Combine(BundledToolsDir, "deno" + ExeSuffix);
        if (File.Exists(bundled))
        {
            EnsureExecutable(bundled);
            return "deno:" + bundled;
        }

        return FindExecutable("deno") is { } deno ? "deno:" + deno
            : FindExecutable("node") is { } node ? "node:" + node
            : null;
    }

    private static string? ResolveFfmpegFolder()
    {
        if (HasBoth(BundledFfmpegDir))
        {
            EnsureExecutable(Path.Combine(BundledFfmpegDir, "ffmpeg" + ExeSuffix));
            EnsureExecutable(Path.Combine(BundledFfmpegDir, "ffprobe" + ExeSuffix));
            return BundledFfmpegDir;
        }

        return SearchFolders().FirstOrDefault(HasBoth);

        static bool HasBoth(string dir) =>
            File.Exists(Path.Combine(dir, "ffmpeg" + ExeSuffix))
            && File.Exists(Path.Combine(dir, "ffprobe" + ExeSuffix));
    }

    private static string? ResolveYtDlp()
    {
        // Release builds ship platform-specific yt-dlp names; accept all of them.
        var bundledNames = OperatingSystem.IsWindows()
            ? new[] { "yt-dlp.exe" }
            : OperatingSystem.IsMacOS()
                ? new[] { "yt-dlp", "yt-dlp_macos" }
                : new[] { "yt-dlp", "yt-dlp_linux", "yt-dlp_linux_aarch64" };

        foreach (var name in bundledNames)
        {
            var path = Path.Combine(BundledToolsDir, name);
            if (File.Exists(path))
            {
                EnsureExecutable(path);
                return Path.GetFullPath(path);
            }
        }

        return SearchFolders()
            .Select(dir => Path.Combine(dir, "yt-dlp" + ExeSuffix))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// First of <paramref name="names"/> (without the .exe suffix) found on PATH or in the usual
    /// install folders (Homebrew, /usr/local/bin, ...). Null when none is installed.
    /// </summary>
    public static string? FindExecutable(params string[] names)
    {
        foreach (var dir in SearchFolders())
        {
            foreach (var name in names)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(dir, name + ExeSuffix);
                }
                catch (ArgumentException)
                {
                    break; // malformed PATH entry
                }

                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> SearchFolders()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (seen.Add(dir))
                yield return dir;
        }

        if (OperatingSystem.IsWindows())
            yield break;

        // GUI apps on macOS do not inherit the shell PATH, so check the usual places.
        string[] extra =
        [
            "/opt/homebrew/bin",
            "/usr/local/bin",
            "/usr/bin",
            "/snap/bin",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin")
        ];

        foreach (var dir in extra)
        {
            if (seen.Add(dir))
                yield return dir;
        }
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return;

        try
        {
            var mode = File.GetUnixFileMode(path);
            const UnixFileMode exec = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((mode & UnixFileMode.UserExecute) == 0)
                File.SetUnixFileMode(path, mode | exec);
        }
        catch
        {
            // read-only install location — the tool may already be executable
        }
    }
}
