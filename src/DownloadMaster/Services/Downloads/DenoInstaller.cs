using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

/// <summary>
/// Gets Deno, which yt-dlp needs for YouTube, from its official releases on GitHub the first time a YouTube link is
/// used. It would make the Windows packages a third larger and many people never need it. Goes into the data folder,
/// like the updates of yt-dlp. Without it yt-dlp still runs, but finds fewer formats.
/// </summary>
public sealed partial class DenoInstaller
{
    private const string DownloadPrefix = "deno-download-";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _notBefore;

    private readonly string _site;
    private readonly Func<string, CancellationToken, Task<string?>> _readVersion;

    /// <param name="site">Address of the project; tests use their own server.</param>
    /// <param name="readVersion">Runs a Deno program and returns the version it reports, null when it does not work.</param>
    public DenoInstaller(string site = "https://github.com/denoland/deno", Func<string, CancellationToken, Task<string?>>? readVersion = null)
    {
        _site = site.TrimEnd('/');
        _readVersion = readVersion ?? ReadVersionAsync;
    }

    /// <summary>0 to 1 while Deno is being downloaded; raised on any thread.</summary>
    public static event Action<double>? Downloading;

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex("[0-9a-fA-F]{64}", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumRegex();

    public static bool IsVersion(string? text) => text is not null && VersionRegex().IsMatch(text);

    /// <summary>Name of this system's program in a release, null when there is none.</summary>
    public static string? AssetName
    {
        get
        {
            var arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
            if (!arm && RuntimeInformation.OSArchitecture != Architecture.X64 || RuntimeInformation.RuntimeIdentifier.Contains("musl"))
                return null;
            if (OperatingSystem.IsWindows())
                return "deno-x86_64-pc-windows-msvc.zip"; // Windows on ARM runs it too
            return $"deno-{(arm ? "aarch64" : "x86_64")}-{(OperatingSystem.IsMacOS() ? "apple-darwin" : "unknown-linux-gnu")}.zip";
        }
    }

    public static bool IsYouTube(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && new[] { "youtube.com", "youtu.be", "youtube-nocookie.com" }.Any(site =>
            uri.IdnHost.Equals(site, StringComparison.OrdinalIgnoreCase) || uri.IdnHost.EndsWith("." + site, StringComparison.OrdinalIgnoreCase));

    /// <summary>Before yt-dlp reads a link. Never fails: without Deno the video may still work.</summary>
    public async Task EnsureForAsync(string? url, CancellationToken ct = default)
    {
        if (!ToolLocator.LacksJsRuntime || AssetName is null || !IsYouTube(url))
            return;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!ToolLocator.LacksJsRuntime || DateTime.UtcNow < _notBefore)
                return; // another download got it, or it has just failed
            await InstallAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _notBefore = DateTime.UtcNow.AddMinutes(5);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Replaces a Deno that is two months old. Part of the daily check for yt-dlp.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (AssetName is null || ToolLocator.OwnDeno is not { } deno || DateTime.UtcNow - File.GetLastWriteTimeUtc(deno) < TimeSpan.FromDays(60))
            return;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await InstallAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Installs the newest version unless it is there already. Throws when that fails.</summary>
    public async Task InstallAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolLocator.UpdatedToolsDir);
        using var alone = YtDlpUpdater.LockFolder();
        string? version;
        using (var latest = await DownloadHttp.GetAsync($"{_site}/releases/latest", null, null, ct).ConfigureAwait(false))
        {
            latest.EnsureSuccessStatusCode();
            version = latest.RequestMessage?.RequestUri?.Segments[^1].Trim('/').TrimStart('v');
        }

        if (!IsVersion(version))
            throw new InvalidDataException("Could not find out the newest Deno version.");

        var target = ToolLocator.UpdatedDenoPath(version!);
        if (File.Exists(target))
        {
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow); // still the newest: ask again in two months
            ToolLocator.ConfigureBundled();
            return;
        }

        // The list has another layout for Windows; the checksum is the only run of 64 hex digits in both.
        var file = $"{_site}/releases/download/v{version}/{AssetName}";
        var sums = ChecksumRegex().Matches(await DownloadHttp.ReadTextAsync(file + ".sha256sum", 4096, ct).ConfigureAwait(false));
        if (sums.Count != 1)
            throw new InvalidDataException($"Deno {version} has no checksum.");

        var zip = Path.Combine(ToolLocator.UpdatedToolsDir, $"{DownloadPrefix}{version}.zip");
        foreach (var old in Directory.GetFiles(ToolLocator.UpdatedToolsDir, DownloadPrefix + "*"))
        {
            if (!old.StartsWith(zip + ".", StringComparison.OrdinalIgnoreCase))
                YtDlpUpdater.TryDelete(old);
        }

        var item = new DownloadItem
        {
            Id = "deno" + version!.Replace(".", "x"),
            Url = file,
            Kind = DownloadKind.DirectFile,
            SaveFolder = ToolLocator.UpdatedToolsDir,
            DesiredFileName = Path.GetFileName(zip),
            ConnectionCount = 16
        };
        Downloading?.Invoke(0);
        await new HttpFileDownloadService().DownloadAsync(item, item.ConnectionCount, new PartProgress(), null, ct).ConfigureAwait(false);

        var program = Path.Combine(ToolLocator.UpdatedToolsDir, $"{DownloadPrefix}{version}{ToolLocator.ExeSuffix}");
        try
        {
            var actual = await FileChecksumService.ComputeSha256Async(item.OutputPath, ct).ConfigureAwait(false);
            if (!actual.Equals(sums[0].Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded Deno does not match its checksum, so it was not installed.");

            using (var archive = ZipFile.OpenRead(item.OutputPath))
            {
                var entry = archive.GetEntry("deno" + ToolLocator.ExeSuffix) ?? throw new InvalidDataException("The Deno archive has no program.");
                entry.ExtractToFile(program, overwrite: true);
            }

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (await _readVersion(program, ct).ConfigureAwait(false) != version)
                throw new InvalidDataException("The downloaded Deno does not work here, so it was not installed.");

            File.SetLastWriteTimeUtc(program, DateTime.UtcNow);
            await YtDlpUpdater.MoveAsync(program, target, ct).ConfigureAwait(false);
        }
        finally
        {
            YtDlpUpdater.TryDelete(item.OutputPath);
            YtDlpUpdater.TryDelete(program);
        }

        ToolLocator.ConfigureBundled();
        foreach (var old in ToolLocator.UpdatedDenos().Skip(1))
            YtDlpUpdater.TryDelete(old);
    }

    private sealed class PartProgress : IProgress<DownloadProgressReport>
    {
        public void Report(DownloadProgressReport value) => Downloading?.Invoke(value.Percent / 100);
    }

    /// <summary>"deno 2.9.10 (stable, release, x86_64-pc-windows-msvc)"</summary>
    private static async Task<string?> ReadVersionAsync(string program, CancellationToken ct)
    {
        try
        {
            var result = await ExternalToolRunner.RunAsync(program, ["--version"], TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            var words = result.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return result is { TimedOut: false, ExitCode: 0 } && words is ["deno", var version, ..] && IsVersion(version) ? version : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null; // cannot be started
        }
    }
}
