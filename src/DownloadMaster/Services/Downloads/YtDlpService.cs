using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

public sealed partial class YtDlpService
{
    private static readonly Dictionary<string, int> QualityMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["144p"] = 144, ["240p"] = 240, ["360p"] = 360, ["480p"] = 480,
        ["720p"] = 720, ["1080p"] = 1080, ["1440p"] = 1440, ["2160p"] = 2160, ["best"] = 9999
    };

    public async Task<VideoInfo> FetchInfoAsync(
        string url,
        string preferredFormat = "mp4",
        InstagramCookieSession? instagram = null,
        bool noPlaylist = false,
        CancellationToken ct = default,
        string? cookieFile = null,
        int? playlistItemIndex = null,
        IReadOnlyDictionary<string, string>? requestHeaders = null)
    {
        EnsureYtDlp();
        var args = BuildBaseArgs(instagram, noPlaylist, cookieFile, url);
        if (playlistItemIndex is int index)
            args += $" --playlist-items {index}";
        if (requestHeaders is { Count: > 0 })
        {
            var headerArgs = new StringBuilder();
            AppendBrowserHeaders(headerArgs, requestHeaders);
            args += headerArgs.ToString();
        }
        args += $" --dump-single-json --skip-download {QuoteArgument(url)}";
        var json = await RunCaptureAsync(args, ct);
        json = ExtractJsonPayload(json);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var info = new VideoInfo
        {
            Title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
            Thumbnail = root.TryGetProperty("thumbnail", out var th) ? th.GetString() ?? "" : "",
            Duration = TryReadDurationSeconds(root),
            Uploader = root.TryGetProperty("uploader", out var u) ? u.GetString() ?? "" : "",
        };

        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            info.IsPlaylist = true;
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Null) continue;
                info.Entries.Add(new VideoInfoEntry
                {
                    Url = entry.TryGetProperty("url", out var eu) ? eu.GetString() ?? entry.GetProperty("webpage_url").GetString() ?? "" : "",
                    Title = entry.TryGetProperty("title", out var et) ? et.GetString() ?? "" : ""
                });
            }
            info.PlaylistCount = info.Entries.Count;
        }
        else
        {
            VideoFormatAnalyzer.PopulateFromJson(info, root, preferredFormat);
        }

        return info;
    }

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        IProgress<DownloadProgressReport>? progress,
        InstagramCookieSession? instagram = null,
        CancellationToken ct = default,
        int? speedLimitKbps = null)
    {
        EnsureYtDlp();
        Directory.CreateDirectory(item.SaveFolder);

        var height = QualityMap.GetValueOrDefault(item.Quality, 1080);
        var outTemplate = FormatHelpers.ApplyTemplate(settings.NamingTemplate, item.Title, item.Quality, item.Format);
        if (!outTemplate.Contains("%(ext)s", StringComparison.Ordinal))
            outTemplate = Path.GetFileNameWithoutExtension(outTemplate) + ".%(ext)s";

        var output = Path.Combine(item.SaveFolder, outTemplate);
        if (item.IsInstagram && !item.NoPlaylist && item.PlaylistItemIndex is null)
        {
            var baseName = Path.GetFileNameWithoutExtension(output);
            var dir = Path.GetDirectoryName(output) ?? item.SaveFolder;
            output = Path.Combine(dir, baseName + "_%(playlist_index)02d.%(ext)s");
        }

        var format = item.IsInstagram
            ? "best[ext=mp4]/best[ext=jpg]/best[ext=webp]/best[ext=png]/best"
            : $"bestvideo[height<={height}]+bestaudio/best[height<={height}]/best";

        var args = new StringBuilder(BuildBaseArgs(instagram, item.NoPlaylist, item.InstagramCookieFile, item.Url));
        if (item.IsInstagram)
            args.Append(" --ignore-no-formats-error");
        if (item.PlaylistItemIndex is int playlistItem)
            args.Append($" --playlist-items {playlistItem}");
        args.Append(" --newline --no-warnings --continue");
        args.Append($" -f \"{format}\"");
        args.Append(" -o ").Append(QuoteArgument(output));
        // Report the finished file ourselves: "newest file in the folder" is wrong while others download too.
        args.Append(" --encoding utf-8 --no-quiet --progress --no-simulate --print ")
            .Append(QuoteArgument($"after_move:{FinishedFilePrefix}%(filepath)s"));
        if (settings.DownloadSubtitles)
            args.Append(" --write-subs --write-auto-subs");
        var limit = speedLimitKbps ?? settings.SpeedLimitKbps;
        if (limit > 0)
            args.Append($" --limit-rate {limit}K");
        AppendBrowserHeaders(args, item.RequestHeaders);
        args.Append(' ').Append(QuoteArgument(item.Url));

        await RunWithProgressAsync(args.ToString(), item, progress, ct);
    }

    /// <summary>Forwards Cookie / Referer / User-Agent captured by the browser extension.</summary>
    private static void AppendBrowserHeaders(StringBuilder args, IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
            return;

        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)
                || name.Contains(':') || name.Contains('"') || value.Contains('\r') || value.Contains('\n'))
                continue;

            args.Append(" --add-header ").Append(QuoteArgument($"{name}:{value}"));
        }
    }

    private const char Backslash = (char)92;

    /// <summary>Quotes one argument using the rules .NET uses to split Process.Arguments on every OS.</summary>
    private static string QuoteArgument(string value)
    {
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == Backslash)
            {
                backslashes++;
                continue;
            }

            if (c == '"')
                sb.Append(Backslash, backslashes * 2 + 1).Append('"');
            else
                sb.Append(Backslash, backslashes).Append(c);

            backslashes = 0;
        }

        sb.Append(Backslash, backslashes * 2).Append('"');
        return sb.ToString();
    }

    private static int TryReadDurationSeconds(JsonElement root)
    {
        if (!root.TryGetProperty("duration", out var duration))
            return 0;

        if (duration.TryGetDouble(out var seconds))
            return (int)Math.Round(seconds);

        if (duration.TryGetInt32(out var whole))
            return whole;

        return 0;
    }

    private static string ExtractJsonPayload(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return output;

        var start = output.IndexOf('{');
        var end = output.LastIndexOf('}');
        if (start >= 0 && end > start)
            return output[start..(end + 1)];

        return output.Trim();
    }

    private static string BuildBaseArgs(
        InstagramCookieSession? instagram = null,
        bool noPlaylist = false,
        string? cookieFile = null,
        string? url = null)
    {
        var sb = new StringBuilder();
        if (ToolLocator.FfmpegFolder is not null)
            sb.Append($" --ffmpeg-location \"{ToolLocator.FfmpegFolder}\"");
        if (instagram is not null)
            sb.Append(instagram.GetYtDlpArguments());
        else if (!string.IsNullOrWhiteSpace(cookieFile))
            sb.Append($" --cookies \"{cookieFile}\"");
        if (noPlaylist)
            sb.Append(" --no-playlist");
        if (instagram is not null || (!string.IsNullOrWhiteSpace(url) && InstagramUrlHelper.IsInstagramUrl(url)))
        {
            sb.Append(" --ignore-no-formats-error");
            sb.Append(" --referer \"https://www.instagram.com/\"");
        }
        return sb.ToString();
    }

    private static void EnsureYtDlp()
    {
        if (ToolLocator.YtDlpExecutable is null)
            throw new FileNotFoundException(
                "yt-dlp not found. " + ToolLocator.InstallHint);
    }

    private async Task RunWithProgressAsync(
        string arguments,
        DownloadItem item,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ToolLocator.YtDlpExecutable!,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            },
            EnableRaisingEvents = true
        };

        process.Start();
        // Cancelling must stop yt-dlp (and the ffmpeg it started), not just stop listening to it.
        using var killOnCancel = ct.Register(() => KillQuietly(process));
        var stderr = new StringBuilder();
        string? finishedFile = null;

        var readOut = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith(FinishedFilePrefix, StringComparison.Ordinal))
                    finishedFile = line[FinishedFilePrefix.Length..].Trim();
                else if (TryParseProgress(line, out var report))
                    progress?.Report(report);
            }
        }, ct);

        var readErr = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line)
                stderr.AppendLine(line);
        }, ct);

        await Task.WhenAll(readOut, readErr);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
            throw new InvalidOperationException(stderr.ToString().Trim());

        item.OutputPath = File.Exists(finishedFile)
            ? finishedFile
            : FindLatestFile(item.SaveFolder) ?? item.OutputPath;
    }

    private const string FinishedFilePrefix = "DownloadMaster-file:";

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // already gone
        }
    }

    private static string? FindLatestFile(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        return Directory.GetFiles(folder)
            .Where(path => !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".temp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static bool TryParseProgress(string line, out DownloadProgressReport report)
    {
        report = default;
        var match = ProgressRegex().Match(line);
        if (!match.Success) return false;

        report = new DownloadProgressReport
        {
            Percent = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            TotalText = match.Groups[2].Value.Trim(),
            SpeedText = match.Groups[3].Value.Trim(),
            EtaText = match.Groups[4].Value.Trim()
        };
        return true;
    }

    private static async Task<string> RunCaptureAsync(string arguments, CancellationToken ct)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = ToolLocator.YtDlpExecutable!,
            Arguments = "--encoding utf-8 " + arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        }) ?? throw new InvalidOperationException("Failed to start yt-dlp");

        using var killOnCancel = ct.Register(() => KillQuietly(process));
        // Both at once: a full stderr pipe would otherwise block yt-dlp for good.
        var readOutput = process.StandardOutput.ReadToEndAsync(ct);
        var readError = process.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(readOutput, readError);
        var output = await readOutput;
        var error = await readError;
        await process.WaitForExitAsync(ct);
        ct.ThrowIfCancellationRequested(); // killed by us: not an error of yt-dlp

        if (process.ExitCode != 0)
            throw new InvalidOperationException(error.Trim());

        return output;
    }

    [GeneratedRegex(@"\[download\]\s+([\d.]+)%.*?at\s+(.+?)\s+ETA\s+(.+)", RegexOptions.Compiled)]
    private static partial Regex ProgressRegex();
}
