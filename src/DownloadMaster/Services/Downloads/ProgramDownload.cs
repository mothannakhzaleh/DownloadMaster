using System.IO;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

/// <summary>
/// Downloads a program that DownloadMaster fetches for itself (its own update, yt-dlp, Deno). The download list tries
/// again after a dropped connection; here nobody does, so this continues as long as attempts still bring something.
/// </summary>
internal static class ProgramDownload
{
    private const int MaxUselessAttempts = 4;

    /// <summary>Pause after a failed attempt, times the number of attempts in a row that brought nothing. Tests shorten it.</summary>
    public static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(3);

    /// <param name="progress">0 to 1.</param>
    public static async Task RunAsync(DownloadItem item, Action<double>? progress, CancellationToken ct)
    {
        var useless = 0;
        while (true)
        {
            var before = Received(item);
            try
            {
                await new HttpFileDownloadService()
                    .DownloadAsync(item, item.ConnectionCount, progress is null ? null : new PartProgress(progress), null, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not (InvalidDataException or UnauthorizedAccessException))
            {
                useless = Received(item) > before ? 0 : useless + 1;
                if (useless >= MaxUselessAttempts)
                    throw;
            }

            await Task.Delay(Pause * (useless + 1), ct).ConfigureAwait(false);
        }
    }

    private static long Received(DownloadItem item) => FileDownloadStateStore.Load(item.Id)?.Segments.Sum(s => s.Downloaded) ?? 0;

    private sealed class PartProgress(Action<double> target) : IProgress<DownloadProgressReport>
    {
        public void Report(DownloadProgressReport value) => target(value.Percent / 100);
    }
}
