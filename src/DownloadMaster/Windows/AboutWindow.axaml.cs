using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using DownloadMaster.Services;
using DownloadMaster.Services.Ui;

namespace DownloadMaster;

public partial class AboutWindow : Window
{
    // Required by the Avalonia XAML loader / designer.
    public AboutWindow() : this(new LocalizationService())
    {
    }

    public AboutWindow(LocalizationService loc)
    {
        InitializeComponent();

        Title = loc.Get("About");
        TitleText.Text = loc.Get("AppTitle");
        VersionText.Text = $"{loc.Get("AboutVersion")} {AppUpdateChecker.CurrentVersion}";
        DescriptionText.Text = loc.Get("AboutDescription");
        FeaturesText.Text = loc.Get("AboutFeatures");
        AuthorPrefixText.Text = loc.Get("AboutAuthorPrefix");
        LicenseText.Text = loc.Get("AboutLicense");
        CloseButton.Content = loc.Get("AboutClose");
        LogsButton.Content = loc.Get("CrashOpenLogs");
        LogsButton.IsVisible = CrashLog.Files().Count > 0;
        FlowDirection = loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    private async void LogsButton_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            PlatformShell.OpenFolder(CrashLog.Folder);
        }
        catch (Exception ex)
        {
            await Dialogs.ShowAsync(this, $"{ex.Message}\n{CrashLog.Folder}", Title ?? "About", DialogKind.Warning);
        }
    }

    private async void Link_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string url })
            return;

        try
        {
            PlatformShell.OpenUrl(url);
        }
        catch (Exception ex)
        {
            await Dialogs.ShowAsync(this, ex.Message, Title ?? "About", DialogKind.Warning);
        }
    }
}
