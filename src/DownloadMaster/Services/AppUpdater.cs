using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

/// <summary>A downloaded and checked setup program.</summary>
public sealed record AppSetup(AppRelease Release, string Path, string Sha256);

/// <summary>
/// Installs a new DownloadMaster over this one: downloads the setup program of the latest release, compares it with
/// the checksum published there, and starts it when the user says so. Only for the installed Windows version; a
/// portable copy and the other systems get the download page. When the tools (yt-dlp, FFmpeg, Deno) here are still
/// good enough for the new version, it takes the small "update" file, which leaves them out. An interrupted download continues later.
/// </summary>
public sealed partial class AppUpdater
{
    private const string Prefix = "DownloadMaster-setup-";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly AppUpdateChecker _checker;

    private readonly int _tools;

    /// <param name="tools">Number of the tool set that is installed; default: this copy's own.</param>
    public AppUpdater(AppUpdateChecker? checker = null, int? tools = null)
    {
        _checker = checker ?? new AppUpdateChecker();
        _tools = tools ?? InstalledTools();
    }

    [GeneratedRegex(@"^DownloadMaster-[0-9A-Za-z.\-]{1,60}-win-x64-(setup|update)\.exe$", RegexOptions.CultureInvariant)]
    private static partial Regex SetupRegex();

    /// <summary>The setup program put this copy here, so it can replace it.</summary>
    public static bool IsSupported { get; } = OperatingSystem.IsWindows() && !AppPaths.IsPortable && AppUpdateChecker.CurrentBuild > 0
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public static string Folder { get; } = Path.Combine(AppPaths.DataDir, "updates");

    /// <summary>Downloads the newest version's setup program. Null when nothing is newer; throws when it fails.</summary>
    /// <param name="progress">0 to 1 while downloading.</param>
    public async Task<AppSetup?> DownloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var files = _checker.LatestFiles;
            var about = await DownloadHttp.ReadTextAsync($"{files}/version.json", 4096, ct).ConfigureAwait(false);
            if (_checker.ReadNewer(about) is not { } release)
                return null;

            // The nightly release is replaced in place. The list names version.json too, so it is clear that both,
            // and the setup program after them, belong to the same build.
            var sums = ReadChecksums(await DownloadHttp.ReadTextAsync($"{files}/SHA256SUMS.txt", 64 * 1024, ct).ConfigureAwait(false));
            if (!sums.TryGetValue("version.json", out var aboutSum)
                || !aboutSum.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(about))), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The new version is being published right now. Try again in a few minutes.");
            string? Find(string kind) => sums.Keys.SingleOrDefault(name => SetupRegex().Match(name).Groups[1].Value == kind);
            var small = release.Tools > 0 && _tools >= release.Tools ? Find("update") : null;
            var asset = small ?? Find("setup")
                ?? throw new InvalidDataException("The new version has no setup program for Windows.");
            var expected = sums[asset];

            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{Prefix}{release.Build}{(small is null ? "" : "-update")}.exe");
            RemoveOthers(release.Build);
            if (File.Exists(path))
            {
                if (await MatchesAsync(path, expected, ct).ConfigureAwait(false))
                    return new AppSetup(release, path, expected);
                YtDlpUpdater.TryDelete(path);
            }

            var item = new DownloadItem
            {
                Id = StateId(release.Build) + (small is null ? "" : "u"),
                Url = $"{files}/{asset}",
                Kind = DownloadKind.DirectFile,
                SaveFolder = Folder,
                DesiredFileName = Path.GetFileName(path),
                ConnectionCount = 16 // some providers slow GitHub down per connection
            };
            await new HttpFileDownloadService()
                .DownloadAsync(item, item.ConnectionCount, progress is null ? null : new PartProgress(progress), null, ct).ConfigureAwait(false);

            if (!await MatchesAsync(item.OutputPath, expected, ct).ConfigureAwait(false))
            {
                YtDlpUpdater.TryDelete(item.OutputPath);
                throw new InvalidDataException("The downloaded setup program does not match its checksum, so it was deleted.");
            }

            WebFileMark.Clear(item.OutputPath); // checked: no warning when it starts
            return new AppSetup(release, item.OutputPath, expected);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Starts the setup program, which replaces this copy and starts the new one. The caller closes the program
    /// right after. The file is checked once more: it may have been waiting for days.
    /// </summary>
    public static void Install(AppSetup setup)
    {
        // Open until it runs, so that nothing can take its place after the check.
        using var file = new FileStream(setup.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(setup.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded setup program has changed since it was checked, so it was not started.");

        var start = new ProcessStartInfo(setup.Path) { UseShellExecute = false, WorkingDirectory = Folder };
        foreach (var argument in SetupArguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The setup program did not start.");
    }

    /// <summary>Shows its progress but asks nothing; "relaunch" is read by packaging/windows/DownloadMaster.iss.</summary>
    internal static IReadOnlyList<string> SetupArguments { get; } =
        ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS", "/relaunch=1"];

    /// <summary>At the start of the program: setup programs that did their work.</summary>
    public static void RemoveInstalled(int? build = null)
    {
        var current = build ?? AppUpdateChecker.CurrentBuild;
        if (current > 0)
            Remove(b => b <= current);
    }

    /// <summary>0 when a tool is missing: then the full setup program puts it back.</summary>
    private static int InstalledTools()
    {
        try
        {
            string[] programs = [ToolLocator.BundledYtDlpPath, Path.Combine(ToolLocator.BundledToolsDir, "deno" + ToolLocator.ExeSuffix),
                Path.Combine(ToolLocator.BundledFfmpegDir, "ffmpeg" + ToolLocator.ExeSuffix), Path.Combine(ToolLocator.BundledFfmpegDir, "ffprobe" + ToolLocator.ExeSuffix)];
            return programs.All(File.Exists) && int.TryParse(File.ReadAllText(Path.Combine(ToolLocator.BundledToolsDir, "toolset.txt")).Trim(), out var number) ? number : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void RemoveOthers(int build) => Remove(b => b != build);

    private static void Remove(Func<int, bool> unwanted)
    {
        if (!Directory.Exists(Folder))
            return;

        foreach (var file in Directory.GetFiles(Folder, Prefix + "*"))
        {
            var digits = new string(Path.GetFileName(file)[Prefix.Length..].TakeWhile(char.IsAsciiDigit).ToArray());
            if (!int.TryParse(digits, out var build) || !unwanted(build))
                continue;

            YtDlpUpdater.TryDelete(file);
            FileDownloadStateStore.Delete(StateId(build));
            FileDownloadStateStore.Delete(StateId(build) + "u");
        }
    }

    private static async Task<bool> MatchesAsync(string path, string expected, CancellationToken ct) =>
        (await FileChecksumService.ComputeSha256Async(path, ct).ConfigureAwait(false)).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ReadChecksums(string list)
    {
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in list.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Length == 64 && parts[0].All(char.IsAsciiHexDigit))
                sums[parts[1].TrimStart('*')] = parts[0];
        }

        return sums;
    }

    private static string StateId(int build) => $"appupdate{build}";

    private sealed class PartProgress(IProgress<double> target) : IProgress<DownloadProgressReport>
    {
        public void Report(DownloadProgressReport value) => target.Report(value.Percent / 100);
    }
}
