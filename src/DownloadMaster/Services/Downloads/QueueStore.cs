using System.IO;
using System.Text.Json;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

/// <summary>One download as saved between runs. Browser cookies and other headers are never written to disk.</summary>
public sealed class SavedDownload
{
    public string Id { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DownloadKind Kind { get; set; }
    public DownloadStatus Status { get; set; }
    public string SaveFolder { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string OutputPath { get; set; } = string.Empty;
    public string PartFilePath { get; set; } = string.Empty;
    public string SizeText { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
    public string Quality { get; set; } = "1080p";
    public string Format { get; set; } = "mp4";
    public bool NoPlaylist { get; set; }
    public int? PlaylistItemIndex { get; set; }
    public bool ConvertWebpToPng { get; set; }
    public int Connections { get; set; } = 8;
    public string? Queue { get; set; }
    public int SpeedLimitKbps { get; set; }
    public bool PausedBySchedule { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>The browser sent cookies or other headers with it, which are gone after a restart.</summary>
    public bool HadBrowserHeaders { get; set; }
}

/// <summary>
/// Keeps a download list on disk so it survives a restart, a crash or a power cut. Changes are written
/// within about a second, always as a whole new file that replaces the old one.
/// </summary>
public sealed class QueueStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Finished, failed and cancelled entries kept; unfinished ones are always kept.</summary>
    private const int MaxFinished = 200;

    private readonly string _path;
    private readonly Func<IEnumerable<DownloadItem>> _items;
    private readonly bool _unfinishedOnly;
    private readonly Timer _timer;
    private readonly object _writeLock = new();
    private bool _stopped;

    /// <param name="fileName">File inside the data folder.</param>
    /// <param name="items">The current list, newest first; called when saving, on any thread.</param>
    /// <param name="unfinishedOnly">Leave completed and plainly cancelled downloads out.</param>
    public QueueStore(string fileName, Func<IEnumerable<DownloadItem>> items, bool unfinishedOnly)
    {
        _path = Path.Combine(AppPaths.DataDir, fileName);
        _items = items;
        _unfinishedOnly = unfinishedOnly;
        _timer = new Timer(_ => SaveNow());
    }

    /// <summary>Save soon (several changes in a row become one write).</summary>
    public void SaveSoon()
    {
        lock (_writeLock)
        {
            if (!_stopped)
                _timer.Change(700, Timeout.Infinite);
        }
    }

    /// <summary>Watch an item: saves when its state, name or place changes.</summary>
    public void Watch(DownloadItem item) =>
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.Title) or nameof(DownloadItem.Url)
                or nameof(DownloadItem.OutputPath) or nameof(DownloadItem.SpeedLimitKbps))
                SaveSoon();
        };

    public void SaveNow()
    {
        List<DownloadItem> items;
        try
        {
            // Outside the lock: the desktop app fetches its list on the UI thread, which may be waiting here.
            items = _items().ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            SaveSoon(); // the list changed while reading it
            return;
        }

        lock (_writeLock)
        {
            if (_stopped)
                return;

            try
            {
                var finished = 0;
                var saved = items
                    .Where(ShouldSave)
                    .Where(i => !IsFinished(i.Status) || ++finished <= MaxFinished)
                    .Select(ToSaved)
                    .ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(saved, JsonOptions));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Disk full or file busy: try again shortly.
                _timer.Change(2000, Timeout.Infinite);
            }
        }
    }

    /// <summary>Final save. Later changes (cancelling everything while shutting down) are not recorded.</summary>
    public void SaveAndStop()
    {
        SaveNow();
        lock (_writeLock)
            _stopped = true;
        _timer.Dispose();
    }

    public void Dispose()
    {
        lock (_writeLock)
            _stopped = true;
        _timer.Dispose();
    }

    /// <summary>The saved list could not be opened; nothing is saved in this session so it stays as it is.</summary>
    public bool LoadFailed { get; private set; }

    public IReadOnlyList<SavedDownload> Load()
    {
        if (!File.Exists(_path))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<SavedDownload>>(ReadPatiently())?
                .Where(s => s is { Id.Length: > 0 } && s.Id.All(char.IsAsciiLetterOrDigit)
                    && Uri.TryCreate(s.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                .ToList() ?? [];
        }
        catch (JsonException)
        {
            // Keep the damaged file for a look instead of silently overwriting it.
            try { File.Copy(_path, $"{_path}.{DateTime.Now:yyyyMMdd-HHmmss}.bad", overwrite: true); } catch { }
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program holds it: better not to save this session than to replace a good list.
            lock (_writeLock)
                _stopped = true;
            LoadFailed = true;
            return [];
        }
    }

    /// <summary>Antivirus and sync tools lock files for a moment; wait up to a second.</summary>
    private string ReadPatiently()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(_path);
            }
            catch (IOException) when (attempt < 6)
            {
                Thread.Sleep(200);
            }
        }
    }

    public static bool IsFinished(DownloadStatus status) =>
        status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Cancelled;

    private bool ShouldSave(DownloadItem item)
    {
        // Needs a temporary Instagram login file that is deleted after each attempt.
        if (item.InstagramCookieTempDir is not null || item.InstagramCookieFile is not null)
            return false;
        return !_unfinishedOnly || item.Status is not (DownloadStatus.Completed or DownloadStatus.Cancelled) || item.CanRetry;
    }

    public static SavedDownload ToSaved(DownloadItem item) => new()
    {
        Id = item.Id,
        Url = item.Url,
        Title = item.Title,
        Kind = item.Kind,
        Status = item.Status,
        SaveFolder = item.SaveFolder,
        FileName = item.DesiredFileName,
        OutputPath = item.OutputPath,
        PartFilePath = item.PartFilePath,
        SizeText = item.SizeText,
        ErrorMessage = item.ErrorMessage,
        Quality = item.Quality,
        Format = item.Format,
        NoPlaylist = item.NoPlaylist,
        PlaylistItemIndex = item.PlaylistItemIndex,
        ConvertWebpToPng = item.ConvertWebpToPng,
        Connections = item.ConnectionCount,
        Queue = item.QueueName,
        SpeedLimitKbps = item.SpeedLimitKbps,
        PausedBySchedule = item.PausedBySchedule,
        CreatedAt = item.CreatedAt,
        HadBrowserHeaders = item.RequestHeaders is { Count: > 0 }
    };

    /// <summary>
    /// Rebuilds an item. Whatever was running comes back as Queued, a pause stays a pause, and an
    /// unfinished download that needed the browser's cookies comes back as Failed with
    /// <paramref name="needsBrowser"/>: catching it again in the browser continues the partial file.
    /// </summary>
    public static DownloadItem ToItem(SavedDownload saved, string needsBrowser)
    {
        var item = new DownloadItem
        {
            Id = saved.Id,
            Url = saved.Url,
            Title = saved.Title,
            Kind = saved.Kind,
            SaveFolder = saved.SaveFolder,
            DesiredFileName = saved.FileName,
            Quality = saved.Quality,
            Format = saved.Format,
            NoPlaylist = saved.NoPlaylist,
            PlaylistItemIndex = saved.PlaylistItemIndex,
            ConvertWebpToPng = saved.ConvertWebpToPng,
            ConnectionCount = saved.Connections,
            QueueName = saved.Queue,
            SpeedLimitKbps = saved.SpeedLimitKbps,
            CreatedAt = saved.CreatedAt,
            PartFilePath = saved.PartFilePath,
            OutputPath = saved.OutputPath,
            SizeText = saved.SizeText,
            ErrorMessage = saved.ErrorMessage,
            Progress = saved.Status == DownloadStatus.Completed ? 100 : SavedProgress(saved)
        };

        var status = saved.Status;
        if (status is DownloadStatus.Fetching or DownloadStatus.Downloading || (status == DownloadStatus.Paused && saved.PausedBySchedule))
            status = DownloadStatus.Queued;
        if (!IsFinished(status) && saved.HadBrowserHeaders)
        {
            status = DownloadStatus.Failed;
            item.ErrorMessage = needsBrowser;
        }

        item.Status = status;
        item.StatusText = status.ToString();
        return item;
    }

    private static double SavedProgress(SavedDownload saved)
    {
        if (saved.Kind != DownloadKind.DirectFile)
            return 0;

        try
        {
            return FileDownloadStateStore.Load(saved.Id) is { TotalBytes: > 0 } state && File.Exists(state.PartPath)
                ? Math.Min(99.9, state.Segments.Sum(s => s.Downloaded) * 100.0 / state.TotalBytes)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
