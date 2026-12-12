using System.IO;
using FFMpegCore;

namespace DownloadMaster.Services;

public static class FfmpegToolHelper
{
    private static bool _configured;

    public static string BinaryFolder =>
        ToolLocator.FfmpegFolder
        ?? throw new InvalidOperationException("FFmpeg is not configured.");

    public static string FfmpegExePath =>
        ToolLocator.FfmpegExePath
        ?? throw new InvalidOperationException("FFmpeg is not configured.");

    public static string FfprobeExePath =>
        ToolLocator.FfprobeExePath
        ?? throw new InvalidOperationException("FFmpeg is not configured.");

    public static bool TryConfigure()
    {
        if (_configured)
            return ToolLocator.HasFfmpeg;

        ToolLocator.ConfigureBundled();
        if (!ToolLocator.HasFfmpeg)
            return false;

        GlobalFFOptions.Configure(new FFOptions
        {
            BinaryFolder = ToolLocator.FfmpegFolder!,
            TemporaryFilesFolder = Path.GetTempPath()
        });

        _configured = true;
        return true;
    }

    internal static async Task<IMediaAnalysis> AnalyseAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureAvailable();

        // Instances leaves a Kill callback registered after FFprobe exits. Disconnect
        // it from the caller as soon as this probe finishes, even on failure.
        using var probe = new CancellationTokenSource();
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                probe.Cancel();
            }
            catch (AggregateException ex)
            {
                // The process can also exit while cancellation is in flight.
                ex.Handle(error => error is InvalidOperationException);
            }
        });
        return await FFProbe.AnalyseAsync(path, cancellationToken: probe.Token);
    }

    public static void EnsureAvailable()
    {
        if (!TryConfigure())
            throw new InvalidOperationException("FFmpeg was not found. " + ToolLocator.InstallHint);
    }
}
