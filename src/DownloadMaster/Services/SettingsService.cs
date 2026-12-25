using System.IO;
using System.Text.Json;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

public sealed class SettingsService
{
    private static readonly string SettingsDir = AppPaths.DataDir;

    private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

    /// <summary>Videos/DownloadMaster (Movies on macOS); falls back to the home folder when the OS has no videos folder.</summary>
    public static string DefaultSaveFolder
    {
        get
        {
            // Sandboxed runs (tests) save inside the sandbox, never in the user's folders.
            if (AppPaths.SandboxDir is { } sandbox)
                return Path.Combine(sandbox, "downloads");

            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (string.IsNullOrWhiteSpace(videos))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                videos = Path.Combine(home, OperatingSystem.IsMacOS() ? "Movies" : "Videos");
            }

            return Path.Combine(videos, "DownloadMaster");
        }
    }

    public AppSettings Current { get; private set; } = CreateDefault();

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                Current = JsonSerializer.Deserialize<AppSettings>(json) ?? CreateDefault();
                Normalize(json);
            }
            else
            {
                Current = CreateDefault();
            }
        }
        catch
        {
            Current = CreateDefault();
            // Defaults are about to replace it: keep the unreadable file so nothing is lost for good.
            try { File.Copy(SettingsPath, SettingsPath + ".bad", overwrite: true); } catch { }
        }

        if (string.IsNullOrWhiteSpace(Current.DefaultSavePath))
            Current.DefaultSavePath = DefaultSaveFolder;

        Directory.CreateDirectory(Current.DefaultSavePath);
        ToolLocator.ConfigureBundled();
    }

    public void Save(AppSettings settings)
    {
        Current = settings;
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(settings.DefaultSavePath);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        // Write-then-rename: a crash or full disk never leaves half a settings file.
        var temp = SettingsPath + ".tmp";
        // The file holds the pairing token: readable by this user only.
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(temp, options))
            writer.Write(json);
        File.Move(temp, SettingsPath, overwrite: true);
        ToolLocator.ConfigureBundled();
    }

    private void Normalize(string json)
    {
        // Devices already paired over HTTP (before HTTPS existed) keep working until the user turns it on.
        if (!string.IsNullOrWhiteSpace(Current.RemoteAccessToken)
            && !json.Contains($"\"{nameof(AppSettings.RemoteAccessHttps)}\"", StringComparison.Ordinal))
            Current.RemoteAccessHttps = false;

        Current.Queues = (Current.Queues ?? [])
            .Where(q => !string.IsNullOrWhiteSpace(q?.Name))
            .DistinctBy(q => q.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static AppSettings CreateDefault() => new()
    {
        DefaultSavePath = DefaultSaveFolder
    };
}
