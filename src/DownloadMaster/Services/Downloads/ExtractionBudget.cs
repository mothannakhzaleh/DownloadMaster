using System.IO;

namespace DownloadMaster.Services;

public sealed class ArchiveTooLargeException(string message) : IOException(message);

/// <summary>
/// Stops an archive that unpacks to far more than it should (a "zip bomb") or that would fill the disk.
/// Counts the bytes really written, because the sizes an archive states can be false.
/// </summary>
public sealed class ExtractionBudget
{
    /// <summary>Up to this size any compression ratio is fine.</summary>
    internal static long AlwaysAllowedBytes { get; set; } = 10L * 1024 * 1024 * 1024;

    internal static Func<string, long> FreeBytes { get; set; } = ReadFreeBytes;

    internal static int MaxRatio { get; set; } = 500;
    private const long MaxReserve = 1024L * 1024 * 1024;
    private const long CheckEvery = 64L * 1024 * 1024;

    private readonly string _folder;
    private readonly long _limit;
    private readonly long _reserve;
    private long _used;
    private long _checkedAt;

    public ExtractionBudget(string folder, long archiveBytes)
    {
        _folder = folder;
        _limit = Math.Max(AlwaysAllowedBytes, archiveBytes > long.MaxValue / MaxRatio ? long.MaxValue : archiveBytes * MaxRatio);
        // Keep some room for the system, but let small archives through on a nearly full disk.
        _reserve = Math.Min(MaxReserve, FreeBytes(folder) / 10);
    }

    /// <summary>Checks the total the archive states, before anything is written.</summary>
    public void CheckTotal(long bytes)
    {
        if (bytes < 0 || bytes > _limit)
            throw TooLarge();
        if (bytes > FreeBytes(_folder) - _reserve)
            throw DiskFull();
    }

    /// <summary>Call before writing <paramref name="bytes"/>.</summary>
    public void Take(long bytes)
    {
        if (bytes < 0 || bytes > _limit - _used)
            throw TooLarge();
        _used += bytes;
        if (_used - _checkedAt < CheckEvery)
            return;

        _checkedAt = _used;
        if (FreeBytes(_folder) - bytes < _reserve)
            throw DiskFull();
    }

    /// <summary>For 7-Zip, which writes by itself.</summary>
    public bool IsDiskNearlyFull => FreeBytes(_folder) < _reserve;

    public static ArchiveTooLargeException DiskFull() => new("not enough free disk space to unpack the archive");

    private static ArchiveTooLargeException TooLarge() =>
        new("the archive unpacks to a suspiciously large size, so it was stopped");

    private static long ReadFreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue; // network share: unknown
        }
    }
}
