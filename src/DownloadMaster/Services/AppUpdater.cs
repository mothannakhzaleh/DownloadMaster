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
/// portable copy and the other systems get the download page. An interrupted download continues later.
/// </summary>
public sealed partial class AppUpdater
{
    private const string Prefix = "DownloadMaster-setup-";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly AppUpdateChecker _checker;

    public AppUpdater(AppUpdateChecker? checker = null) => _checker = checker ?? new AppUpdateChecker();

    [GeneratedRegex(@"^DownloadMaster-[0-9A-Za-z.\-]{1,60}-win-x64-setup\.exe$", RegexOptions.CultureInvariant)]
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
            var asset = sums.Keys.SingleOrDefault(name => SetupRegex().IsMatch(name))
                ?? throw new InvalidDataException("The new version has no setup program for Windows.");
            var expected = sums[asset];

            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{Prefix}{release.Build}.exe");
            RemoveOthers(release.Build);
            if (File.Exists(path))
            {
                if (await MatchesAsync(path, expected, ct).ConfigureAwait(false))
                    return new AppSetup(release, path, expected);
                YtDlpUpdater.TryDelete(path);
            }

            var item = new DownloadItem
            {
                Id = StateId(release.Build),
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
