using System.IO;
using DownloadMaster.Models;

namespace DownloadMaster.Services.Remote;

/// <summary>
/// The download list of the headless server: a DownloadManager plus the items it was given, with no
/// UI. The desktop app has its own host (MainWindow) because its list lives on the UI thread.
/// </summary>
public sealed class ManagerRemoteHost : IRemoteHost
{
    private readonly DownloadManager _manager;
    private readonly SettingsService _settings;
    private readonly List<DownloadItem> _items = [];
    private readonly Lock _gate = new();
    private readonly QueueStore? _store;

    /// <param name="storeName">File in the data folder that keeps the list across restarts; null = memory only.</param>
    public ManagerRemoteHost(DownloadManager manager, SettingsService settings, string saveFolder, string? storeName = null)
    {
        if (storeName is not null)
            _store = new QueueStore(storeName, () => Items, unfinishedOnly: false);
        _manager = manager;
        _settings = settings;
        SaveFolder = Path.GetFullPath(saveFolder);
    }

    public string SaveFolder { get; }

    /// <summary>Raised when an item is added (the console prints it).</summary>
    public event Action<DownloadItem>? ItemAdded;

    public IReadOnlyList<DownloadItem> Items
    {
        get { lock (_gate) return [.. _items]; }
    }

    public Task<IReadOnlyList<RemoteDownload>> ListAsync()
    {
        lock (_gate)
            return Task.FromResult<IReadOnlyList<RemoteDownload>>(_items.Select(RemoteDownload.From).ToList());
    }

    public async Task<RemoteDownload> AddAsync(string url, string folder, string? fileName, bool asVideo)
    {
        var item = CreateItem(url, folder, fileName, asVideo, _settings.Current);
        await AddItemAsync(item);
        return RemoteDownload.From(item);
    }

    /// <summary>Queue a ready item (e.g. one caught by the browser extension, with its cookies).</summary>
    public async Task AddItemAsync(DownloadItem item)
    {
        lock (_gate)
            _items.Insert(0, item);
        Watch(item);
        await _manager.EnqueueAsync(item);
        _store?.SaveSoon();
    }

    private void Watch(DownloadItem item)
    {
        ItemAdded?.Invoke(item);
        _store?.Watch(item);
    }

    /// <summary>The saved list could not be opened, so nothing is saved in this run.</summary>
    public bool StoreUnavailable => _store?.LoadFailed == true;

    /// <summary>
    /// Brings back the list of the last run: interrupted downloads continue (file downloads from where
    /// they stopped), paused ones stay paused. Returns how many were started.
    /// </summary>
    public async Task<int> RestoreAsync()
    {
        if (_store is null)
            return 0;

        var items = _store.Load()
            .Select(s => QueueStore.ToItem(s, "Needs the browser's cookies, which are not kept on disk: download it again in the browser."))
            .ToList();
        lock (_gate)
            _items.AddRange(items);

        var started = 0;
        foreach (var item in items.AsEnumerable().Reverse()) // oldest first, as they were added
        {
            Watch(item);
            _manager.Track(item);
            if (item.Status != DownloadStatus.Queued)
                continue;
            await _manager.EnqueueAsync(item);
            started++;
        }

        return started;
    }

    /// <summary>Saves the list as it is now, then stops the running downloads (their partial files stay).</summary>
    public void SaveAndStop()
    {
        _store?.SaveAndStop();
        foreach (var item in Items.Where(i => i.CanCancel))
            _manager.Cancel(item);
    }

    public Task<bool> ActAsync(string id, string action)
    {
        DownloadItem? item;
        lock (_gate)
            item = _items.FirstOrDefault(i => i.Id == id);
        if (item is null)
            return Task.FromResult(false);

        switch (action)
        {
            case "pause":
                _manager.Pause(item);
                break;
            case "resume":
                if (item.Kind != DownloadKind.DirectFile && item.Status is DownloadStatus.Failed or DownloadStatus.Cancelled)
                    _ = _manager.EnqueueAsync(item);
                else
                    _manager.Resume(item);
                break;
            case "cancel":
                _manager.Cancel(item);
                break;
            case "remove":
                if (item.CanCancel)
                    _manager.Cancel(item);
                _manager.Untrack(item);
                lock (_gate)
                    _items.Remove(item);
                _store?.SaveSoon();
                break;
            default:
                return Task.FromResult(false);
        }

        return Task.FromResult(true);
    }

    /// <summary>A queue item for a plain file (multi-connection engine) or a video page (yt-dlp).</summary>
    public static DownloadItem CreateItem(string url, string folder, string? fileName, bool asVideo, AppSettings settings, string? id = null)
    {
        Directory.CreateDirectory(folder);
        if (asVideo)
        {
            return new DownloadItem
            {
                Url = url,
                Title = fileName ?? string.Empty,
                QueueName = settings.MediaQueue,
                Quality = settings.DefaultQuality,
                Format = settings.PreferredFormat,
                SaveFolder = folder,
                NoPlaylist = true
            };
        }

        DirectDownloadLinkResolver.EnsureSupported(url);
        return new DownloadItem
        {
            Id = id ?? Guid.NewGuid().ToString("N"),
            Url = url,
            Kind = DownloadKind.DirectFile,
            Title = fileName ?? url,
            DesiredFileName = fileName,
            ConnectionCount = settings.FileDownloadConnections,
            SaveFolder = folder
        };
    }
}
