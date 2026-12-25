using DownloadMaster.Models;

namespace DownloadMaster.Services.Queue;

/// <summary>
/// The daily windows of every queue: one <see cref="QueueScheduler"/> for Main and one per named queue.
/// UI-agnostic; the owner calls <see cref="Tick"/> from a timer.
/// </summary>
public sealed class QueueSet
{
    private readonly Func<DownloadItem, Task> _start;
    private readonly Action<DownloadItem> _pause;
    private readonly Action<DownloadItem> _resume;
    private readonly Func<DownloadItem, bool> _withdraw;
    private readonly Func<IEnumerable<DownloadItem>> _items;
    private readonly Func<DateTime>? _clock;
    private readonly Dictionary<string, QueueScheduler> _schedulers = new(StringComparer.OrdinalIgnoreCase);
    private AppSettings _settings = new();

    /// <param name="withdraw">Takes back an item waiting for a slot (DownloadManager.Withdraw).</param>
    public QueueSet(
        Func<DownloadItem, Task> start,
        Action<DownloadItem> pause,
        Action<DownloadItem> resume,
        Func<DownloadItem, bool> withdraw,
        Func<IEnumerable<DownloadItem>> items,
        Func<DateTime>? clock = null)
    {
        _start = start;
        _pause = pause;
        _resume = resume;
        _withdraw = withdraw;
        _items = items;
        _clock = clock;
        Create(DownloadQueue.Main);
    }

    public event Action? Changed;

    public QueueSchedule MainSchedule => _schedulers[DownloadQueue.Main].Schedule;

    public int HeldCount => _schedulers.Values.Sum(s => s.HeldCount);

    public bool IsHeld(DownloadItem item) => _schedulers.Values.Any(s => s.IsHeld(item));

    public bool HasSchedule(DownloadItem item) => For(item).Schedule.IsEnabled;

    /// <summary>When the item's queue opens next.</summary>
    public DateTime NextStart(DownloadItem item) => For(item).NextStart;

    /// <summary>The earliest opening among the queues that hold something (or Main's).</summary>
    public DateTime NextStartOfHeld() =>
        _schedulers.Values.Where(s => s.HeldCount > 0).Select(s => s.NextStart)
            .DefaultIfEmpty(_schedulers[DownloadQueue.Main].NextStart).Min();

    /// <summary>
    /// Applies queues and times. Downloads follow a renamed queue (<see cref="DownloadQueue.RenamedFrom"/>);
    /// those of a deleted queue move to Main.
    /// </summary>
    public async Task ConfigureAsync(AppSettings settings)
    {
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var queue in settings.Queues)
        {
            if (queue.RenamedFrom is { } old && _schedulers.ContainsKey(old))
                renamed[old] = queue.Name;
        }

        // A queue is gone when no queue carries on its downloads, even if another one took its name.
        bool Continues(string name) =>
            settings.Queues.Any(q => string.Equals(q.RenamedFrom ?? q.Name, name, StringComparison.OrdinalIgnoreCase));
        var deleted = _schedulers.Keys.Where(n => n != DownloadQueue.Main && !Continues(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var queue in settings.Queues)
            queue.RenamedFrom = null;

        // Every queue whose name disappears gives up its items; they start over under their new name.
        var restart = new List<DownloadItem>();
        var vanished = _schedulers.Keys
            .Where(n => n != DownloadQueue.Main && (renamed.ContainsKey(n) || deleted.Contains(n)))
            .ToList();
        foreach (var name in vanished)
        {
            restart.AddRange(_schedulers[name].TakeHeld());
            foreach (var item in _items().Where(i => IsIn(i, name) && _withdraw(i)).ToList())
                restart.Add(item);
        }

        foreach (var item in _items().Where(i => i.QueueName is not null).ToList())
        {
            if (renamed.TryGetValue(item.QueueName!, out var name))
                item.QueueName = name;
            else if (deleted.Contains(item.QueueName!))
                item.QueueName = DownloadQueue.Main;
        }

        _settings = settings;
        foreach (var name in vanished)
            _schedulers.Remove(name);
        foreach (var queue in settings.Queues.Where(q => !_schedulers.ContainsKey(q.Name)))
            Create(queue.Name);

        await _schedulers[DownloadQueue.Main].ConfigureAsync(QueueSchedule.From(
            settings.SchedulerStartEnabled, settings.SchedulerStartTime, settings.SchedulerStopEnabled, settings.SchedulerStopTime));
        foreach (var queue in settings.Queues)
        {
            await _schedulers[queue.Name].ConfigureAsync(QueueSchedule.From(
                queue.StartEnabled, queue.StartTime, queue.StopEnabled, queue.StopTime));
        }

        foreach (var item in restart)
            await StartOrHoldAsync(item);
    }

    /// <summary>Starts the item now or holds it until its queue's window opens. True when held.</summary>
    public Task<bool> StartOrHoldAsync(DownloadItem item)
    {
        // First start: videos go to the queue chosen for them, everything else to Main.
        item.QueueName ??= item.Kind == DownloadKind.DirectFile ? DownloadQueue.Main : _settings.MediaQueue;
        return For(item).StartOrHoldAsync(item);
    }

    /// <summary>
    /// Moves an item to another queue. A waiting download follows the new queue's limit and window at
    /// once; a running one keeps running and only its speed limit changes.
    /// </summary>
    public async Task MoveAsync(DownloadItem item, string queueName)
    {
        var restart = IsHeld(item);
        var paused = item.PausedBySchedule;
        Forget(item);
        item.PausedBySchedule = paused; // the new queue's window decides when it goes on
        restart |= _withdraw(item);
        item.QueueName = queueName;
        if (restart)
            await StartOrHoldAsync(item);
        For(item).Tick();
        Changed?.Invoke();
    }

    public void Forget(DownloadItem item)
    {
        foreach (var scheduler in _schedulers.Values)
            scheduler.Forget(item);
    }

    public async Task ReleaseAllAsync()
    {
        foreach (var scheduler in _schedulers.Values.ToList())
            await scheduler.ReleaseAllAsync();
    }

    public void Tick()
    {
        foreach (var scheduler in _schedulers.Values.ToList())
            scheduler.Tick();
    }

    private QueueScheduler For(DownloadItem item) => _schedulers[DownloadQueue.Resolve(_settings, item.QueueName)];

    private bool IsIn(DownloadItem item, string name) =>
        string.Equals(DownloadQueue.Resolve(_settings, item.QueueName), name, StringComparison.OrdinalIgnoreCase);

    private void Create(string name)
    {
        var scheduler = new QueueScheduler(
            _start,
            _pause,
            _resume,
            () => _items().Where(i => IsIn(i, name)),
            _clock,
            _withdraw);
        scheduler.Changed += () => Changed?.Invoke();
        _schedulers[name] = scheduler;
    }
}
