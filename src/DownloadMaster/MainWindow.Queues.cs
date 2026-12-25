using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DownloadMaster.Models;
using DownloadMaster.Services;
using DownloadMaster.Services.Queue;

namespace DownloadMaster;

/// <summary>Named queues, per-download limits, the "only while in use" speed limit and the saved download list.</summary>
public partial class MainWindow
{
    private static readonly int[] ItemSpeedChoices = [0, 5120, 2048, 1024, 500, 100];

    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private QueueStore? _store;

    // ---- speed limit --------------------------------------------------------------------------

    /// <summary>Applies the global limit, lifted while nobody uses the computer when that option is on.</summary>
    private void ApplySpeedLimit()
    {
        var s = _settings.Current;
        var watch = s.SpeedLimitOnlyWhenInUse && s.SpeedLimitKbps > 0;
        _idleTimer.IsEnabled = watch;
        _downloads.SetSpeedLimit(watch
            ? IdleDetector.EffectiveLimitKbps(s.SpeedLimitKbps, true, s.SpeedLimitIdleMinutes, IdleDetector.GetIdleTime())
            : s.SpeedLimitKbps);
    }

    // ---- "⋯" menu of a download -----------------------------------------------------------------

    private void ItemOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control button || FindItem(sender) is not { } item)
            return;

        var speed = new MenuItem { Header = _loc.Get("EngineSpeedLimit") };
        // An own value set elsewhere stays visible as a choice.
        foreach (var kbps in ItemSpeedChoices.Append(item.SpeedLimitKbps).Distinct())
        {
            speed.Items.Add(Choice(
                kbps == 0 ? _loc.Get("EngineSpeedUnlimited") : FormatHelpers.FormatSpeed(kbps * 1024.0),
                item.SpeedLimitKbps == kbps,
                () => item.SpeedLimitKbps = kbps));
        }

        var current = DownloadQueue.Resolve(_settings.Current, item.QueueName);
        var queues = new MenuItem { Header = _loc.Get("QueueMoveTo"), IsEnabled = _settings.Current.Queues.Count > 0 };
        foreach (var name in _settings.Current.Queues.Select(q => q.Name).Prepend(DownloadQueue.Main))
        {
            queues.Items.Add(Choice(
                name.Length == 0 ? _loc.Get("QueueMain") : name,
                string.Equals(name, current, StringComparison.OrdinalIgnoreCase),
                async () =>
                {
                    await _scheduler.MoveAsync(item, name);
                    RefreshItemStatusText(item);
                    _store?.SaveSoon();
                }));
        }

        var menu = new MenuFlyout();
        menu.Items.Add(speed);
        menu.Items.Add(queues);
        menu.ShowAt(button);

        static MenuItem Choice(string text, bool selected, Action choose)
        {
            var choice = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = selected };
            choice.Click += (_, _) => choose();
            return choice;
        }
    }

    private string QueuedText(DownloadItem item)
    {
        var text = _scheduler.IsHeld(item)
            ? string.Format(_loc.Get("QueueScheduledFor"), FormatStart(_scheduler.NextStart(item)))
            : _loc.Get("StatusQueued");
        var queue = DownloadQueue.Resolve(_settings.Current, item.QueueName);
        return queue.Length == 0 ? text : $"{text} · {queue}";
    }

    // ---- the list survives a restart ------------------------------------------------------------

    /// <summary>
    /// Brings back unfinished downloads. Scheduled ones wait for their window again; everything else
    /// stays stopped until the user continues it, so starting the app never starts traffic by surprise.
    /// </summary>
    private void RestoreDownloads()
    {
        _store = new QueueStore("queue.json", () => Dispatcher.UIThread.Invoke(() => _items.ToList()), unfinishedOnly: true);
        foreach (var saved in _store.Load())
        {
            var item = QueueStore.ToItem(saved, _loc.Get("QueueNeedsBrowser"));
            var waits = item.Status == DownloadStatus.Queued && _scheduler.HasSchedule(item);
            if (item.Status == DownloadStatus.Queued && !waits)
            {
                if (item.Kind == DownloadKind.DirectFile)
                {
                    item.Status = DownloadStatus.Paused;
                }
                else
                {
                    item.ErrorMessage = _loc.Get("QueueInterrupted");
                    item.Status = DownloadStatus.Failed;
                }
            }

            _items.Add(item);
            AttachItemHandlers(item);
            _downloads.Track(item);
            RefreshItemStatusText(item);
            if (waits)
                _ = StartOrScheduleAsync(item);
        }

        if (_store.LoadFailed)
            StatusText.Text = _loc.Get("QueueListLocked");
        _items.CollectionChanged += (_, _) => _store.SaveSoon();
    }
}
