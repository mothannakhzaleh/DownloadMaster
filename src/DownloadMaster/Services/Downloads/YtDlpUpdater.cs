using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

/// <param name="Updated">False: the installed version was already the newest.</param>
public sealed record YtDlpUpdateResult(bool Updated, string Version);

/// <summary>
/// Gets the newest yt-dlp from its official releases on GitHub. The new program goes into the data folder under a
/// name with its version (see <see cref="ToolLocator"/>): the installation is never changed, running downloads keep
/// the program they started with, and a failed update leaves everything as it was. An interrupted one continues later.
/// </summary>
public sealed partial class YtDlpUpdater
{
    private const int MaxListBytes = 64 * 1024;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly string _site;
    private readonly Func<string, CancellationToken, Task<string?>> _readVersion;

    /// <param name="site">Address of the project; tests use their own server.</param>
    /// <param name="readVersion">Runs a yt-dlp program and returns the version it reports, null when it does not work.</param>
    public YtDlpUpdater(string site = "https://github.com/yt-dlp/yt-dlp", Func<string, CancellationToken, Task<string?>>? readVersion = null)
    {
        _site = site.TrimEnd('/');
        _readVersion = readVersion ?? ReadVersionAsync;
    }

    // 2026.12.12, or 2026.12.12.1 for a second release on one day.
    [GeneratedRegex(@"^\d{4}\.\d{2}\.\d{2}(\.\d{1,6})?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    public static bool IsVersion(string? text) => text is not null && VersionRegex().IsMatch(text);

    /// <summary>Like CompareTo; an unknown version is older than any known one.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < 4; i++)
        {
            if (x[i] != y[i])
                return x[i].CompareTo(y[i]);
        }

        return 0;

        static int[] Parts(string? version)
        {
            var parts = new int[4];
            if (IsVersion(version))
            {
                var numbers = version!.Split('.');
                for (var i = 0; i < numbers.Length; i++)
                    parts[i] = int.Parse(numbers[i], System.Globalization.CultureInfo.InvariantCulture);
            }

            return parts;
        }
    }

    /// <summary>Name of this system's program in a release, null when there is none.</summary>
    public static string? AssetName => (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.OSArchitecture) switch
    {
        (true, _, Architecture.X64) => "yt-dlp.exe",
        (true, _, Architecture.Arm64) => "yt-dlp_arm64.exe",
        (_, true, _) => "yt-dlp_macos",
        (false, false, Architecture.X64) => RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "yt-dlp_musllinux" : "yt-dlp_linux",
        (false, false, Architecture.Arm64) => RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "yt-dlp_musllinux_aarch64" : "yt-dlp_linux_aarch64",
        _ => null
    };

    /// <summary>Version of the yt-dlp in use; starts the program when its version is not written down.</summary>
    public async Task<string?> CurrentVersionAsync(CancellationToken ct = default) =>
        ToolLocator.YtDlpVersion ?? (ToolLocator.YtDlpExecutable is { } program ? await _readVersion(program, ct).ConfigureAwait(false) : null);

    /// <summary>Installs the newest version unless it is in use already. Throws when that fails.</summary>
    /// <param name="progress">0 to 1 while downloading.</param>
    public async Task<YtDlpUpdateResult> UpdateAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var asset = AssetName ?? throw new NotSupportedException("yt-dlp has no program for this system.");
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ToolLocator.IsForeignYtDlp)
                throw new NotSupportedException($"This yt-dlp was installed by another program; update it there ({ToolLocator.YtDlpExecutable}).");

            var latest = await LatestVersionAsync(ct).ConfigureAwait(false);
            var current = await CurrentVersionAsync(ct).ConfigureAwait(false);
            if (IsVersion(current) && CompareVersions(current, latest) >= 0)
                return new YtDlpUpdateResult(false, current!);

            Directory.CreateDirectory(ToolLocator.UpdatedToolsDir);
            using var alone = LockFolder();
            var files = $"{_site}/releases/download/{latest}";
            var expected = FindChecksum(await ReadTextAsync($"{files}/SHA2-256SUMS", ct).ConfigureAwait(false), asset)
                ?? throw new InvalidDataException($"The release {latest} has no checksum for {asset}.");

            var temp = Path.Combine(ToolLocator.UpdatedToolsDir, DownloadPrefix + latest + ToolLocator.ExeSuffix);
            RemoveLeftovers(keep: temp);
            var downloaded = await DownloadAsync($"{files}/{asset}", temp, latest, progress, ct).ConfigureAwait(false);
            try
            {
                var actual = await FileChecksumService.ComputeSha256Async(downloaded, ct).ConfigureAwait(false);
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded yt-dlp does not match its checksum, so it was not installed.");

                WebFileMark.Clear(downloaded); // checked: no warning when it starts
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(downloaded, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                // Before anything uses it: does it start on this computer?
                var reported = await _readVersion(downloaded, ct).ConfigureAwait(false);
                if (reported != latest)
                    throw new InvalidDataException($"The downloaded yt-dlp does not work here (it reports '{reported}'), so it was not installed.");

                await MoveAsync(downloaded, ToolLocator.UpdatedYtDlpPath(latest), ct).ConfigureAwait(false);
            }
            finally
            {
                TryDelete(downloaded);
            }

            ToolLocator.ConfigureBundled();
            RemoveOldVersions();
            return new YtDlpUpdateResult(true, latest);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Checks about once a day while <paramref name="enabled"/> says so. Only replaces a yt-dlp that came with
    /// DownloadMaster: one from Homebrew or a package manager is theirs to update.
    /// </summary>
    public async Task RunDailyAsync(Func<bool> enabled, Action<string>? onUpdated, CancellationToken ct)
    {
        var mark = Path.Combine(ToolLocator.UpdatedToolsDir, "last-check");
        try
        {
            // Not in the middle of the program's start.
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    if (enabled() && ToolLocator.YtDlpVersion is not null
                        && DateTime.UtcNow - File.GetLastWriteTimeUtc(mark) is var age && (age > TimeSpan.FromDays(1) || age < TimeSpan.Zero))
                    {
                        try
                        {
                            var result = await UpdateAsync(null, ct).ConfigureAwait(false);
                            if (result.Updated)
                                onUpdated?.Invoke(result.Version);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                        {
                            // Does not work here: downloading it again every hour would not help
                        }

                        Directory.CreateDirectory(ToolLocator.UpdatedToolsDir);
                        await File.WriteAllTextAsync(mark, string.Empty, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // Offline, disk full, GitHub down: the current version stays, try again later.
                }

                await Task.Delay(TimeSpan.FromHours(1), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // closing
        }
    }

    /// <summary>The app and the command-line server share the folder; only one of them may update at a time.</summary>
    private static FileStream LockFolder()
    {
        try
        {
            return new FileStream(Path.Combine(ToolLocator.UpdatedToolsDir, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new IOException("Another DownloadMaster program is updating yt-dlp right now.", ex);
        }
    }

    /// <summary>The page "latest" redirects to the newest release; unlike GitHub's API it has no hourly limit.</summary>
    private async Task<string> LatestVersionAsync(CancellationToken ct)
    {
        using var response = await DownloadHttp.GetAsync($"{_site}/releases/latest", null, null, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var version = response.RequestMessage?.RequestUri?.Segments[^1].Trim('/');
        return IsVersion(version) ? version! : throw new InvalidDataException("Could not find out the newest yt-dlp version.");
    }

    private static string? FindChecksum(string list, string asset) =>
        list.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == asset && parts[0].Length == 64 && parts[0].All(char.IsAsciiHexDigit))
            .Select(parts => parts[0])
            .FirstOrDefault();

    private static async Task<string> ReadTextAsync(string url, CancellationToken ct)
    {
        using var response = await DownloadHttp.GetAsync(url, null, null, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var text = new MemoryStream();
        var buffer = new byte[8 * 1024];
        int read;
        while ((read = await DownloadHttp.ReadAsync(body, buffer, stall, ct).ConfigureAwait(false)) > 0)
        {
            text.Write(buffer, 0, read);
            if (text.Length > MaxListBytes)
                throw new InvalidDataException("The list of checksums is larger than it can be.");
        }

        return System.Text.Encoding.ASCII.GetString(text.ToArray());
    }

    /// <summary>
    /// Uses the file engine: several connections, the speed limit, and an interrupted download continues the next
    /// time, even after a restart. Returns the path of the finished file.
    /// </summary>
    private static async Task<string> DownloadAsync(string url, string path, string version, IProgress<double>? progress, CancellationToken ct)
    {
        TryDelete(path); // finished but never checked: not to be trusted
        var item = new DownloadItem
        {
            Id = StateId(version),
            Url = url,
            Kind = DownloadKind.DirectFile,
            SaveFolder = ToolLocator.UpdatedToolsDir,
            DesiredFileName = Path.GetFileName(path),
            ConnectionCount = 4
        };
        await new HttpFileDownloadService()
            .DownloadAsync(item, item.ConnectionCount, progress is null ? null : new PartProgress(progress), null, ct).ConfigureAwait(false);
        return item.OutputPath;
    }

    private const string DownloadPrefix = "download-";

    private static string StateId(string version) => "ytdlp" + version.Replace(".", string.Empty);

    private sealed class PartProgress(IProgress<double> target) : IProgress<DownloadProgressReport>
    {
        public void Report(DownloadProgressReport value) => target.Report(value.Percent / 100);
    }

    /// <summary>What "yt-dlp --version" prints. The first start unpacks the program and is scanned by the antivirus, so it may take a while.</summary>
    private static async Task<string?> ReadVersionAsync(string program, CancellationToken ct)
    {
        try
        {
            var result = await ExternalToolRunner.RunAsync(program, ["--ignore-config", "--version"], TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            var version = result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return result is { TimedOut: false, ExitCode: 0 } && IsVersion(version) ? version : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null; // cannot be started
        }
    }

    /// <summary>The antivirus may still hold a program that has just run.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(from, to, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Keeps the version before the newest: another DownloadMaster program may be using it right now.</summary>
    private static void RemoveOldVersions()
    {
        foreach (var (_, path) in ToolLocator.UpdatedYtDlps().Skip(2))
            TryDelete(path);
    }

    /// <summary>Unfinished downloads of other versions.</summary>
    private static void RemoveLeftovers(string keep)
    {
        foreach (var file in Directory.GetFiles(ToolLocator.UpdatedToolsDir, DownloadPrefix + "*"))
        {
            if (file.StartsWith(keep, StringComparison.OrdinalIgnoreCase))
                continue;

            TryDelete(file);
            var version = Path.GetFileName(file)[DownloadPrefix.Length..].Replace(".part", string.Empty);
            if (ToolLocator.ExeSuffix.Length > 0)
                version = version.Replace(ToolLocator.ExeSuffix, string.Empty);
            if (IsVersion(version))
                FileDownloadStateStore.Delete(StateId(version));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // in use: next time
        }
    }
}
