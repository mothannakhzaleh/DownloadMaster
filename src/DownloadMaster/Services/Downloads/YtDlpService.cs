using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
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
        await new DenoInstaller().EnsureForAsync(url, ct);
        var args = BuildBaseArgs(noPlaylist, cookieFile ?? CookieFileOf(instagram), url);
        if (playlistItemIndex is int index)
            args.AddRange(["--playlist-items", index.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["--no-warnings", "--dump-single-json", "--skip-download", url]);
        var json = await RunCaptureAsync(args, HeaderOptions(requestHeaders), ct);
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
        await new DenoInstaller().EnsureForAsync(item.Url, ct);
        Directory.CreateDirectory(item.SaveFolder);

        if (!ToolLocator.HasFfmpeg && !item.IsInstagram && FileType(item.Format) == "mp3")
            throw new FileNotFoundException("MP3 needs FFmpeg, which was not found. " + ToolLocator.InstallHint);
        var args = BuildDownloadArguments(item, settings, speedLimitKbps, CookieFileOf(instagram), ToolLocator.HasFfmpeg);
        await RunWithProgressAsync(args, HeaderOptions(item.RequestHeaders), item, progress, ct);
    }

    /// <summary>The yt-dlp command line of one download, without the browser's headers (see <see cref="HeaderOptions"/>).</summary>
    public static IReadOnlyList<string> BuildDownloadArguments(
        DownloadItem item,
        AppSettings settings,
        int? speedLimitKbps = null,
        string? instagramCookieFile = null,
        bool hasFfmpeg = true)
    {
        var height = QualityMap.GetValueOrDefault(item.Quality, 1080);
        var name = OutputName(settings.NamingTemplate, item.Title, item.Quality, item.Format);
        if (item.IsInstagram && !item.NoPlaylist && item.PlaylistItemIndex is null)
            name += "_%(playlist_index)02d";
        name += WorkingMark(item);

        var args = BuildBaseArgs(item.NoPlaylist, item.InstagramCookieFile ?? instagramCookieFile, item.Url);
        if (item.PlaylistItemIndex is int playlistItem)
            args.AddRange(["--playlist-items", playlistItem.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["--newline", "--no-warnings", "--continue"]);
        if (item.IsInstagram)
            args.AddRange(["-f", "best[ext=mp4]/best[ext=jpg]/best[ext=webp]/best[ext=png]/best"]);
        else
            args.AddRange(FormatArguments(hasFfmpeg ? item.Format : string.Empty, height)); // joining and converting need FFmpeg
        args.AddRange(["-o", Path.Combine(EscapeForTemplate(item.SaveFolder), name + ".%(ext)s")]);
        // Report the finished file ourselves: "newest file in the folder" is wrong while others download too.
        args.AddRange(["--encoding", "utf-8", "--no-quiet", "--progress", "--no-simulate",
            "--print", $"after_move:{FinishedFilePrefix}%(filepath)s"]);
        if (settings.DownloadSubtitles)
            args.AddRange(["--write-subs", "--write-auto-subs"]);
        var limit = speedLimitKbps ?? settings.SpeedLimitKbps;
        if (limit > 0)
            args.AddRange(["--limit-rate", $"{limit}K"]);
        args.Add(item.Url);
        return args;
    }

    /// <summary>
    /// Which streams to take and what file to make of them. The resolution comes first; among equal ones the
    /// streams that fit the chosen file type. Nothing is re-encoded except for MP3, so WebM is only possible
    /// when the site has it (otherwise the site's own type is kept).
    /// </summary>
    private static IEnumerable<string> FormatArguments(string format, int height)
    {
        var video = $"bestvideo[height<={height}]+bestaudio/best[height<={height}]/best";
        return FileType(format) switch
        {
            "mp3" => ["-f", "bestaudio/best", "--extract-audio", "--audio-format", "mp3", "--audio-quality", "0"],
            "mp4" => ["-f", video, "-S", "res,fps,ext:mp4:m4a", "--merge-output-format", "mp4"],
            "webm" => ["-f", video, "-S", "res,fps,ext:webm:webm", "--merge-output-format", "webm/mkv"],
            "mkv" => ["-f", video, "--merge-output-format", "mkv", "--remux-video", "mkv"],
            _ => ["-f", video]
        };
    }

    /// <summary>
    /// Added to the file name while yt-dlp converts to another type. It takes "name.mp4" for its own source, so an
    /// earlier download of that name would be converted and then deleted. The same whenever the same thing is downloaded, to continue a partial file.
    /// </summary>
    private static string WorkingMark(DownloadItem item)
    {
        var type = FileType(item.Format);
        if (item.IsInstagram || type is not ("mp3" or "mkv"))
            return string.Empty;

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{item.Url}\n{type}\n{item.Quality}\n{item.PlaylistItemIndex}"));
        return $" [dm-{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}]";
    }

    private static string FileType(string format) => format.Trim().TrimStart('.').ToLowerInvariant();

    /// <summary>Takes the mark off the finished file and off the subtitles next to it. Returns the file's final path.</summary>
    private static string RemoveWorkingMark(string file, string mark)
    {
        var folder = Path.GetDirectoryName(file)!;
        var workingName = Path.GetFileNameWithoutExtension(file);
        if (mark.Length == 0 || !workingName.EndsWith(mark, StringComparison.Ordinal))
            return file;

        var final = HttpFileDownloadService.MoveToFreeName(file, Path.Combine(folder, workingName[..^mark.Length] + Path.GetExtension(file)));
        foreach (var other in Directory.GetFiles(folder))
        {
            var name = Path.GetFileName(other);
            if (name.StartsWith(workingName + ".", StringComparison.Ordinal) && !name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
                HttpFileDownloadService.MoveToFreeName(other, Path.Combine(folder, Path.GetFileNameWithoutExtension(final) + name[workingName.Length..]));
        }

        return final;
    }

    /// <summary>File name without extension, as a yt-dlp output template. Fields such as %(id)s in the user's own pattern still work.</summary>
    private static string OutputName(string pattern, string title, string quality, string format)
    {
        foreach (var ending in new[] { ".{ext}", ".%(ext)s" })
        {
            if (pattern.EndsWith(ending, StringComparison.Ordinal))
                pattern = pattern[..^ending.Length];
        }

        if (FileType(format) == "mp3")
            pattern = pattern.Replace("_{quality}", string.Empty); // a picture size says nothing about sound

        const string titleMark = "\u0001";
        var name = FormatHelpers.ApplyTemplate(pattern.Replace("{title}", titleMark), string.Empty, quality, format);
        var safeTitle = FormatHelpers.SanitizeFileName(string.IsNullOrWhiteSpace(title) ? "download" : title);
        return name.Replace(titleMark, EscapeForTemplate(safeTitle));
    }

    /// <summary>
    /// Text that yt-dlp must use as it is: "%" starts a field, and "$NAME" or "%NAME%" would be replaced by an
    /// environment variable. A field that does not exist, with the character as its default, avoids both.
    /// </summary>
    private static string EscapeForTemplate(string text) =>
        string.Concat(text.Select(c => c is '%' or '$' ? $"%(downloadmaster_none|{c})s" : c.ToString()));

    /// <summary>
    /// Cookie / Referer / User-Agent from the browser as yt-dlp options. They go in through its standard input:
    /// every program on the computer can read a command line, and a file could be left behind. yt-dlp
    /// itself sends the cookies only to the site of the link.
    /// </summary>
    public static string HeaderOptions(IReadOnlyDictionary<string, string>? headers)
    {
        var options = new StringBuilder();
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)
                || name.Contains(':') || name.Any(char.IsControl) || value.Any(char.IsControl))
                continue;

            var safe = AsciiHeader(name, value);
            if (safe.Length == 0)
                continue;

            // Read like a shell line: inside single quotes everything is literal except the quote itself.
            options.Append("--add-header '").Append($"{name}:{safe}".Replace("'", "'\"'\"'")).Append("'\n");
        }

        return options.ToString();
    }

    /// <summary>
    /// yt-dlp reads its input in the system's code page and cannot send most other letters in a header, so: addresses
    /// percent-encoded as browsers do, and single cookies with such letters left out.
    /// </summary>
    private static string AsciiHeader(string name, string value)
    {
        if (value.All(char.IsAscii))
            return value;
        if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
            return string.Join("; ", value.Split(';', StringSplitOptions.TrimEntries).Where(pair => pair.Length > 0 && pair.All(char.IsAscii)));
        return name.Equals("Referer", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? uri.AbsoluteUri
            : string.Empty;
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

    private static string? CookieFileOf(InstagramCookieSession? session) =>
        session is null
            ? null
            : session.HasCookies
                ? session.CookieFilePath
                : throw new InvalidOperationException(session.ExportError ?? "No Instagram cookies found.");

    private static List<string> BuildBaseArgs(bool noPlaylist, string? cookieFile, string url)
    {
        var args = new List<string>();
        if (ToolLocator.FfmpegFolder is { } ffmpeg)
            args.AddRange(["--ffmpeg-location", ffmpeg]);
        if (ToolLocator.JsRuntime is { } runtime)
            args.AddRange(["--js-runtimes", runtime]);
        if (!string.IsNullOrWhiteSpace(cookieFile))
            args.AddRange(["--cookies", cookieFile]);
        if (noPlaylist)
            args.Add("--no-playlist");
        if (InstagramUrlHelper.IsInstagramUrl(url))
            args.AddRange(["--ignore-no-formats-error", "--referer", "https://www.instagram.com/"]);
        return args;
    }

    /// <summary>Starts yt-dlp; <paramref name="secretOptions"/> are handed over through its standard input.</summary>
    private static Process Start(IEnumerable<string> arguments, string secretOptions)
    {
        var info = new ProcessStartInfo
        {
            FileName = ToolLocator.YtDlpExecutable!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (secretOptions.Length > 0)
        {
            info.ArgumentList.Add("--config-locations");
            info.ArgumentList.Add("-");
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        var process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start yt-dlp");
        try
        {
            process.StandardInput.Write(secretOptions);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended at once; its exit code and error output say why.
        }

        return process;
    }

    private static void EnsureYtDlp()
    {
        // Another DownloadMaster program may have updated it and removed this version.
        if (!File.Exists(ToolLocator.YtDlpExecutable))
            ToolLocator.ConfigureBundled();
        if (ToolLocator.YtDlpExecutable is null)
            throw new FileNotFoundException(
                "yt-dlp not found. " + ToolLocator.InstallHint);
    }

    private async Task RunWithProgressAsync(
        IReadOnlyList<string> arguments,
        string secretOptions,
        DownloadItem item,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        using var process = Start(arguments, secretOptions);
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
            throw new InvalidOperationException(ErrorText(stderr.ToString()));

        if (File.Exists(finishedFile))
            finishedFile = RemoveWorkingMark(finishedFile, WorkingMark(item));
        item.OutputPath = File.Exists(finishedFile)
            ? finishedFile
            : FindLatestFile(item.SaveFolder) ?? item.OutputPath;
        if (File.Exists(finishedFile))
            WebFileMark.Set(finishedFile);
    }

    private const string FinishedFilePrefix = "DownloadMaster-file:";

    /// <summary>What went wrong, without yt-dlp's remarks about how it gets the browser's headers.</summary>
    private static string ErrorText(string stderr) =>
        string.Join(Environment.NewLine, stderr
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith("Reading options from STDIN", StringComparison.Ordinal)
                && !line.StartsWith("Deprecated Feature:", StringComparison.Ordinal)))
            .Trim();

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

    private static async Task<string> RunCaptureAsync(IEnumerable<string> arguments, string secretOptions, CancellationToken ct)
    {
        using var process = Start(["--encoding", "utf-8", .. arguments], secretOptions);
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
            throw new InvalidOperationException(ErrorText(error));

        return output;
    }

    [GeneratedRegex(@"\[download\]\s+([\d.]+)%.*?at\s+(.+?)\s+ETA\s+(.+)", RegexOptions.Compiled)]
    private static partial Regex ProgressRegex();
}
