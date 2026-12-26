using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using DownloadMaster.Models;
using DownloadMaster.Services;
using DownloadMaster.Services.Queue;
using DownloadMaster.Services.Ui;

namespace DownloadMaster;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _original;
    private readonly LocalizationService _loc;
    private readonly List<LanguageOption> _languages;
    private readonly AutoStartService _autoStart;
    private readonly bool _autoStartWasEnabled;
    private string? _newRemoteToken;
    private List<DownloadQueue> _queues = [];
    private string _mediaQueue = string.Empty;

    public AppSettings? ResultSettings { get; private set; }

    // Required by the Avalonia XAML loader / designer.
    public SettingsWindow() : this(new AppSettings(), new LocalizationService())
    {
    }

    public SettingsWindow(AppSettings current, LocalizationService loc, AutoStartService? autoStart = null)
    {
        InitializeComponent();
        _original = current;
        _loc = loc;
        _autoStart = autoStart ?? AutoStartService.CreateDefault();

        _languages = LocalizationService.SupportedLanguages
            .Select(lang => new LanguageOption(lang, LocalizationService.GetNativeLanguageName(lang)))
            .ToList();
        LanguageCombo.ItemsSource = _languages;

        ApplyLabels();
        LoadSettings(current);

        // The sign-in entry lives in the OS, not settings.json: show what is really there.
        StartWithOsCheck.IsVisible = AutoStartService.IsSupported;
        _autoStartWasEnabled = AutoStartService.IsSupported && _autoStart.IsEnabled();
        StartWithOsCheck.IsChecked = _autoStartWasEnabled;

        FlowDirection = _loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Closed += (_, _) => _closed.Cancel();
        Opened += async (_, _) => await ShowYtDlpVersionAsync();
    }

    private readonly CancellationTokenSource _closed = new();

    // Goes on when the window is closed (a slow connection needs many minutes) and shows up again when it reopens.
    private static Task<YtDlpUpdateResult>? _ytDlpUpdate;
    private static double _ytDlpUpdatePart;

    private async Task ShowYtDlpVersionAsync()
    {
        if (_ytDlpUpdate is not null)
        {
            await WatchYtDlpUpdateAsync();
            return;
        }

        try
        {
            var version = await new YtDlpUpdater().CurrentVersionAsync(_closed.Token);
            if (YtDlpUpdateButton.IsEnabled) // no update was started meanwhile
                YtDlpStatusText.Text = version is null
                    ? _loc.Get("SettingsYtDlpNone")
                    : string.Format(_loc.Get("SettingsYtDlpVersion"), version);
        }
        catch (OperationCanceledException)
        {
            // closed
        }
    }

    private async void YtDlpUpdateButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_ytDlpUpdate is null)
        {
            _ytDlpUpdatePart = 0;
            var progress = new Progress<double>(part => _ytDlpUpdatePart = part);
            _ytDlpUpdate = Task.Run(() => new YtDlpUpdater().UpdateAsync(progress));
        }

        await WatchYtDlpUpdateAsync();
    }

    private async Task WatchYtDlpUpdateAsync()
    {
        if (_ytDlpUpdate is not { } update)
            return;

        YtDlpUpdateButton.IsEnabled = false;
        while (!update.IsCompleted)
        {
            YtDlpStatusText.Text = _ytDlpUpdatePart > 0
                ? string.Format(_loc.Get("SettingsYtDlpDownloading"), (int)(_ytDlpUpdatePart * 100))
                : _loc.Get("SettingsYtDlpChecking");
            await Task.WhenAny(update, Task.Delay(500));
            if (_closed.IsCancellationRequested)
                return;
        }

        _ytDlpUpdate = null;
        YtDlpUpdateButton.IsEnabled = true;
        try
        {
            var result = await update;
            YtDlpStatusText.Text = string.Format(_loc.Get(result.Updated ? "SettingsYtDlpUpdated" : "SettingsYtDlpNewest"), result.Version);
        }
        catch (Exception ex)
        {
            YtDlpStatusText.Text = string.Format(_loc.Get("SettingsYtDlpFailed"), ex.Message);
        }
    }

    private void LoadSettings(AppSettings s)
    {
        SavePathBox.Text = s.DefaultSavePath;
        ConcurrentCombo.SelectedIndex = Math.Clamp(s.MaxConcurrentDownloads - 1, 0, 4);
        FileDownloadConnectionsCombo.SelectedIndex = GetFileConnectionsIndex(s.FileDownloadConnections);
        ThemeCombo.SelectedIndex = s.Theme == AppTheme.Light ? 1 : 0;
        MinimizeToTrayCheck.IsChecked = s.MinimizeToTray;
        ClipboardMonitorCheck.IsChecked = s.ClipboardMonitor;
        SortCategoriesCheck.IsChecked = s.SortIntoCategoryFolders;
        ExtractArchivesCheck.IsChecked = s.ExtractArchivesWhenDone;
        DeleteArchiveCheck.IsChecked = s.DeleteArchiveAfterExtract;
        ScanAntivirusCheck.IsChecked = s.ScanDownloadsWithAntivirus;
        SchedulerStartCheck.IsChecked = s.SchedulerStartEnabled;
        SchedulerStartBox.Text = s.SchedulerStartTime;
        SchedulerStopCheck.IsChecked = s.SchedulerStopEnabled;
        SchedulerStopBox.Text = s.SchedulerStopTime;
        UpdateNoticeCheck.IsChecked = s.NotifyAboutUpdates;
        YtDlpAutoCheck.IsChecked = s.UpdateYtDlpAutomatically;
        _queues = s.Queues;
        _mediaQueue = s.MediaQueue;
        IdleLimitCheck.IsChecked = s.SpeedLimitOnlyWhenInUse;
        IdleMinutesBox.Value = Math.Clamp(s.SpeedLimitIdleMinutes, 1, 240);
        RemoteHttpsCheck.IsChecked = s.RemoteAccessHttps;
        RemoteEnabledCheck.IsChecked = s.RemoteAccessEnabled;
        RemoteNetworkCheck.IsChecked = s.RemoteAccessOnNetwork;
        RemotePortBox.Text = s.RemoteAccessPort.ToString();
        ShowRemoteStatus();
        LanguageCombo.SelectedItem = _languages.FirstOrDefault(l => l.Language == s.Language);
    }

    private void ApplyLabels()
    {
        Title = _loc.Get("Settings");
        HeaderText.Text = _loc.Get("Settings");
        SavePathLabel.Text = _loc.Get("SavePath");
        MaxConcurrentLabel.Text = _loc.Get("MaxConcurrent");
        FileDownloadConnectionsLabel.Text = _loc.Get("FileDownloadConnections");
        ThemeLabel.Text = _loc.Get("Theme");
        MinimizeToTrayCheck.Content = _loc.Get("SettingsMinimizeToTray");
        StartWithOsCheck.Content = _loc.Get("SettingsStartWithOs");
        ClipboardMonitorCheck.Content = _loc.Get("SettingsClipboardMonitor");
        SortCategoriesText.Text = _loc.Get("SettingsSortCategories");
        AfterDownloadHeader.Text = _loc.Get("SettingsAfterDownloadHeader");
        ExtractArchivesText.Text = _loc.Get("SettingsExtractArchives");
        DeleteArchiveCheck.Content = _loc.Get("SettingsDeleteArchive");
        ScanAntivirusText.Text = _loc.Get("SettingsScanAntivirus");
        AfterDownloadHintText.Text = _loc.Get("SettingsAfterDownloadHint");
        UpdateNoticeText.Text = _loc.Get("SettingsUpdateNotice");
        YtDlpHeader.Text = _loc.Get("SettingsYtDlpHeader");
        YtDlpAutoText.Text = _loc.Get("SettingsYtDlpAuto");
        YtDlpUpdateButton.Content = _loc.Get("SettingsYtDlpUpdate");
        YtDlpHintText.Text = _loc.Get("SettingsYtDlpHint");
        SchedulerHeader.Text = _loc.Get("SettingsSchedulerHeader");
        SchedulerStartCheck.Content = _loc.Get("SettingsSchedulerStart");
        SchedulerStopCheck.Content = _loc.Get("SettingsSchedulerStop");
        SchedulerHintText.Text = _loc.Get("SettingsSchedulerHint");
        SchedulerStartBox.FlowDirection = FlowDirection.LeftToRight;
        SchedulerStopBox.FlowDirection = FlowDirection.LeftToRight;
        BrowserExtensionButton.Content = _loc.Get("SettingsBrowserExtension");
        RemoteHeader.Text = _loc.Get("SettingsRemoteHeader");
        RemoteEnabledText.Text = _loc.Get("SettingsRemoteEnabled");
        RemoteNetworkText.Text = _loc.Get("SettingsRemoteNetwork");
        QueuesButton.Content = _loc.Get("SettingsQueues");
        IdleLimitCheck.Content = _loc.Get("SettingsIdleLimit");
        IdleMinutesLabel.Text = _loc.Get("SettingsIdleMinutes");
        RemoteHttpsCheck.Content = _loc.Get("SettingsRemoteHttps");
        Avalonia.Automation.AutomationProperties.SetName(RemoteQrImage, _loc.Get("SettingsRemoteQr"));
        RemotePortLabel.Text = _loc.Get("SettingsRemotePort");
        RemoteCopyButton.Content = _loc.Get("SettingsRemoteCopyLink");
        RemoteNewTokenButton.Content = _loc.Get("SettingsRemoteNewToken");
        RemoteHintText.Text = _loc.Get("SettingsRemoteHint");
        LanguageLabel.Text = _loc.Get("Language");
        SaveButton.Content = _loc.Get("Save");
        CancelButton.Content = _loc.Get("Cancel");
        ResetButton.Content = _loc.Get("Reset");
        ThemeCombo.ItemsSource = new[] { _loc.Get("ThemeDark"), _loc.Get("ThemeLight") };
    }

    private async void BrowseSavePath_Click(object? sender, RoutedEventArgs e)
    {
        var folder = await Pickers.PickFolderAsync(this, _loc.Get("SavePath"), SavePathBox.Text);
        if (folder is not null)
            SavePathBox.Text = folder;
    }

    private void BrowserExtensionButton_Click(object? sender, RoutedEventArgs e) =>
        (Avalonia.Application.Current as App)?.ShowExtensionInstaller();

    private async void QueuesButton_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new QueuesWindow(_queues, _mediaQueue, _loc);
        if (await dialog.ShowDialog<bool>(this) && dialog.Result is { } result)
            (_queues, _mediaQueue) = result;
    }

    private async void SaveButton_Click(object? sender, RoutedEventArgs e)
    {
        var startOn = SchedulerStartCheck.IsChecked == true;
        var stopOn = SchedulerStopCheck.IsChecked == true;
        var startText = SchedulerStartBox.Text?.Trim() ?? string.Empty;
        var stopText = SchedulerStopBox.Text?.Trim() ?? string.Empty;
        if ((startOn && !QueueSchedule.TryParseTime(startText, out _))
            || (stopOn && !QueueSchedule.TryParseTime(stopText, out _)))
        {
            await Dialogs.ShowAsync(this, _loc.Get("SettingsSchedulerInvalidTime"), _loc.Get("SettingsSchedulerHeader"), DialogKind.Warning);
            return;
        }

        var remotePortText = RemotePortBox.Text?.Trim() ?? string.Empty;
        if (!int.TryParse(remotePortText, out var remotePort) || remotePort is < 1024 or > 65535)
        {
            await Dialogs.ShowAsync(this, _loc.Get("SettingsRemoteInvalidPort"), _loc.Get("SettingsRemoteHeader"), DialogKind.Warning);
            return;
        }

        var result = Clone(_original);
        result.RemoteAccessEnabled = RemoteEnabledCheck.IsChecked == true;
        result.RemoteAccessOnNetwork = RemoteNetworkCheck.IsChecked == true;
        result.RemoteAccessPort = remotePort;
        result.RemoteAccessHttps = RemoteHttpsCheck.IsChecked == true;
        result.Queues = _queues;
        result.MediaQueue = _mediaQueue;
        result.NotifyAboutUpdates = UpdateNoticeCheck.IsChecked == true;
        result.UpdateYtDlpAutomatically = YtDlpAutoCheck.IsChecked == true;
        result.SpeedLimitOnlyWhenInUse = IdleLimitCheck.IsChecked == true;
        result.SpeedLimitIdleMinutes = (int)(IdleMinutesBox.Value ?? 5);
        if (_newRemoteToken is not null)
            result.RemoteAccessToken = _newRemoteToken;
        result.DefaultSavePath = SavePathBox.Text?.Trim() ?? string.Empty;
        result.MaxConcurrentDownloads = ConcurrentCombo.SelectedIndex + 1;
        result.FileDownloadConnections = ParseConnections(FileDownloadConnectionsCombo);
        result.Theme = ThemeCombo.SelectedIndex == 1 ? AppTheme.Light : AppTheme.Dark;
        result.Language = LanguageCombo.SelectedItem is LanguageOption lang ? lang.Language : AppLanguage.English;
        result.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        result.ClipboardMonitor = ClipboardMonitorCheck.IsChecked == true;
        result.SortIntoCategoryFolders = SortCategoriesCheck.IsChecked == true;
        result.ExtractArchivesWhenDone = ExtractArchivesCheck.IsChecked == true;
        result.DeleteArchiveAfterExtract = DeleteArchiveCheck.IsChecked == true;
        result.ScanDownloadsWithAntivirus = ScanAntivirusCheck.IsChecked == true;
        result.SchedulerStartEnabled = startOn;
        result.SchedulerStopEnabled = stopOn;
        if (QueueSchedule.TryParseTime(startText, out var start))
            result.SchedulerStartTime = QueueSchedule.FormatTime(start);
        if (QueueSchedule.TryParseTime(stopText, out var stop))
            result.SchedulerStopTime = QueueSchedule.FormatTime(stop);

        var wantAutoStart = StartWithOsCheck.IsChecked == true;
        if (AutoStartService.IsSupported && wantAutoStart != _autoStartWasEnabled)
        {
            try
            {
                _autoStart.SetEnabled(wantAutoStart);
            }
            catch (Exception ex)
            {
                await Dialogs.ShowAsync(this, string.Format(_loc.Get("SettingsStartWithOsFailed"), ex.Message),
                    _loc.Get("Settings"), DialogKind.Warning);
            }
        }

        ResultSettings = result;
        Close(true);
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>Shows whether remote access is running and its pairing link(s).</summary>
    private void ShowRemoteStatus()
    {
        var app = Avalonia.Application.Current as App;
        var links = app?.RemotePairingLinks ?? [];
        if (app?.RemoteAccessError is { } error)
            RemoteStatusText.Text = string.Format(_loc.Get("SettingsRemoteError"), error);
        else if (links.Count == 0)
            RemoteStatusText.Text = _loc.Get("SettingsRemoteOff");
        else
            RemoteStatusText.Text = _loc.Get(_original.RemoteAccessOnNetwork ? "SettingsRemoteRunning" : "SettingsRemoteRunningLocal");

        RemoteLinkText.Text = string.Join(Environment.NewLine, links);
        RemoteLinkText.IsVisible = links.Count > 0;
        RemoteCopyButton.IsVisible = links.Count > 0;

        // A code only helps another device, so not for a server that listens on this computer alone.
        var showCode = links.Count > 0 && _original.RemoteAccessOnNetwork;
        if (showCode)
        {
            using var png = new MemoryStream(Services.Remote.RemoteQr.Png(links[0]));
            RemoteQrImage.Source = new Avalonia.Media.Imaging.Bitmap(png);
        }

        RemoteQrBorder.IsVisible = showCode;
        RemoteFingerprintText.IsVisible = showCode && app?.RemoteFingerprint is not null;
        RemoteFingerprintText.Text = string.Format(_loc.Get("SettingsRemoteFingerprint"), app?.RemoteFingerprint);
    }

    private async void RemoteCopyButton_Click(object? sender, RoutedEventArgs e)
    {
        var links = (Avalonia.Application.Current as App)?.RemotePairingLinks ?? [];
        if (links.Count == 0 || Clipboard is null)
            return;

        await Clipboard.SetTextAsync(links[0]);
        RemoteStatusText.Text = _loc.Get("SettingsRemoteCopied");
    }

    private void RemoteNewTokenButton_Click(object? sender, RoutedEventArgs e)
    {
        _newRemoteToken = Services.Remote.RemoteSecurity.NewToken();
        RemoteLinkText.IsVisible = false;
        RemoteQrBorder.IsVisible = false;
        RemoteFingerprintText.IsVisible = false;
        RemoteCopyButton.IsVisible = false;
        RemoteStatusText.Text = _loc.Get("SettingsRemoteTokenChanged");
    }

    private void ResetButton_Click(object? sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings
        {
            DefaultSavePath = SettingsService.DefaultSaveFolder,
            Theme = _original.Theme,
            Language = _original.Language
        };
        LoadSettings(defaults);
    }

    /// <summary>Deep copy, so every setting (including ones this window does not show) survives a save.</summary>
    private static AppSettings Clone(AppSettings source) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(source)) ?? new AppSettings();

    private static int ParseConnections(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Content: string text } && int.TryParse(text, out var value)
            ? value
            : 8;

    private static int GetFileConnectionsIndex(int connections) => connections switch
    {
        <= 4 => 0,
        <= 8 => 1,
        <= 12 => 2,
        _ => 3
    };

    private sealed record LanguageOption(AppLanguage Language, string DisplayName);
}
