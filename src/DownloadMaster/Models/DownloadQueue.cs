using System.Text.Json.Serialization;

namespace DownloadMaster.Models;

/// <summary>
/// A named download queue with its own limits and daily window. The Main queue is not listed here: it is
/// the name "" and uses AppSettings.MaxConcurrentDownloads and the Scheduler* settings.
/// </summary>
public sealed class DownloadQueue
{
    public const string Main = "";
    public const int MaxParallel = 10;

    public string Name { get; set; } = string.Empty;
    /// <summary>The name before an edit, until its downloads have been carried over (QueueSet.ConfigureAsync).</summary>
    [JsonIgnore] public string? RenamedFrom { get; set; }
    /// <summary>Downloads this queue runs at once.</summary>
    public int MaxConcurrent { get; set; } = 2;
    /// <summary>Shared by every download of this queue, on top of the global limit; 0 = unlimited.</summary>
    public int SpeedLimitKbps { get; set; }
    public bool StartEnabled { get; set; }
    public string StartTime { get; set; } = "02:00";
    public bool StopEnabled { get; set; }
    public string StopTime { get; set; } = "07:00";

    /// <summary>The queue called <paramref name="name"/>, or null for Main and for queues that no longer exist.</summary>
    public static DownloadQueue? Find(AppSettings settings, string? name) =>
        string.IsNullOrEmpty(name)
            ? null
            : settings.Queues.FirstOrDefault(q => string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The queue name an item really runs in: Main when its queue was deleted.</summary>
    public static string Resolve(AppSettings settings, string? name) => Find(settings, name)?.Name ?? Main;
}
