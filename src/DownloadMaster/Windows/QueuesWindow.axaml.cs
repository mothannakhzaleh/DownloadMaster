using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using DownloadMaster.Models;
using DownloadMaster.Services;
using DownloadMaster.Services.Queue;
using DownloadMaster.Services.Ui;

namespace DownloadMaster;

/// <summary>Edits copies of the named queues; the caller takes <see cref="Result"/> when the dialog returns true.</summary>
public partial class QueuesWindow : Window
{
    private readonly LocalizationService _loc;
    private readonly ObservableCollection<DownloadQueue> _queues;
    private DownloadQueue? _mediaQueue;

    public (List<DownloadQueue> Queues, string MediaQueue)? Result { get; private set; }

    // Required by the Avalonia XAML loader / designer.
    public QueuesWindow() : this([], string.Empty, new LocalizationService())
    {
    }

    public QueuesWindow(IEnumerable<DownloadQueue> queues, string mediaQueue, LocalizationService loc)
    {
        InitializeComponent();
        _loc = loc;
        _queues = new ObservableCollection<DownloadQueue>(queues.Select(Copy));
        _mediaQueue = _queues.FirstOrDefault(q => string.Equals(q.Name, mediaQueue, StringComparison.OrdinalIgnoreCase));

        Title = _loc.Get("QueuesTitle");
        HintText.Text = _loc.Get("QueuesHint");
        EmptyText.Text = _loc.Get("QueuesEmpty");
        AddButton.Content = _loc.Get("QueuesAdd");
        MediaLabel.Text = _loc.Get("QueuesMedia");
        CancelButton.Content = _loc.Get("Cancel");
        OkButton.Content = _loc.Get("DialogOk");
        Resources["QueueNameLabel"] = _loc.Get("QueuesName");
        Resources["QueueAtOnceLabel"] = _loc.Get("QueuesAtOnce");
        Resources["QueueSpeedLabel"] = _loc.Get("QueuesSpeed");
        Resources["QueueStartLabel"] = _loc.Get("SettingsSchedulerStart");
        Resources["QueueStopLabel"] = _loc.Get("SettingsSchedulerStop");
        Resources["RemoveLabel"] = _loc.Get("Remove");
        FlowDirection = _loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        QueueList.ItemsSource = _queues;
        MediaCombo.DropDownOpened += (_, _) => BindMediaCombo(); // names may have been edited
        MediaCombo.SelectionChanged += (_, _) =>
        {
            if (MediaCombo.SelectedItem is MediaOption option)
                _mediaQueue = option.Queue;
        };
        Refresh();
    }

    private void Refresh()
    {
        EmptyText.IsVisible = _queues.Count == 0;
        if (_mediaQueue is not null && !_queues.Contains(_mediaQueue))
            _mediaQueue = null;
        BindMediaCombo();
    }

    private void BindMediaCombo()
    {
        var selected = _mediaQueue;
        var options = new List<MediaOption> { new(null, _loc.Get("QueueMain")) };
        options.AddRange(_queues.Select(q => new MediaOption(q, q.Name)));
        MediaCombo.ItemsSource = options;
        MediaCombo.SelectedItem = options.First(o => o.Queue == selected);
    }

    private void AddButton_Click(object? sender, RoutedEventArgs e)
    {
        var name = _loc.Get("QueuesNewName");
        for (var n = 2; _queues.Any(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
            name = $"{_loc.Get("QueuesNewName")} {n}";
        _queues.Add(new DownloadQueue { Name = name });
        Refresh();
    }

    private void RemoveQueue_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DownloadQueue queue })
            _queues.Remove(queue);
        Refresh();
    }

    private async void OkButton_Click(object? sender, RoutedEventArgs e)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Main", _loc.Get("QueueMain") };
        foreach (var queue in _queues)
        {
            queue.Name = queue.Name?.Trim() ?? string.Empty;
            if (queue.Name.Length == 0 || !names.Add(queue.Name))
            {
                await Dialogs.ShowAsync(this, _loc.Get("QueuesBadName"), Title ?? string.Empty, DialogKind.Warning);
                return;
            }

            if ((queue.StartEnabled && !QueueSchedule.TryParseTime(queue.StartTime, out _))
                || (queue.StopEnabled && !QueueSchedule.TryParseTime(queue.StopTime, out _)))
            {
                await Dialogs.ShowAsync(this, $"{queue.Name}: {_loc.Get("SettingsSchedulerInvalidTime")}", Title ?? string.Empty, DialogKind.Warning);
                return;
            }
        }

        foreach (var queue in _queues.Where(q => string.Equals(q.RenamedFrom, q.Name, StringComparison.OrdinalIgnoreCase)))
            queue.RenamedFrom = null;
        Result = (_queues.ToList(), _mediaQueue?.Name ?? string.Empty);
        Close(true);
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private static DownloadQueue Copy(DownloadQueue q) => new()
    {
        Name = q.Name,
        RenamedFrom = q.RenamedFrom ?? q.Name,
        MaxConcurrent = q.MaxConcurrent,
        SpeedLimitKbps = q.SpeedLimitKbps,
        StartEnabled = q.StartEnabled,
        StartTime = q.StartTime,
        StopEnabled = q.StopEnabled,
        StopTime = q.StopTime
    };

    private sealed record MediaOption(DownloadQueue? Queue, string Text)
    {
        public override string ToString() => Text;
    }
}
