using System.IO;

namespace DownloadMaster.Services;

/// <summary>
/// Windows' "this file came from the internet" mark, which browsers set too: SmartScreen checks marked
/// programs and Office opens marked documents in Protected View. Does nothing on macOS and Linux.
/// </summary>
public static class WebFileMark
{
    private const string Stream = ":Zone.Identifier";

    public static void Set(string? path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try
        {
            // The address is left out: it can hold a login token.
            var written = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(Path.GetFullPath(path) + Stream, "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.SetLastWriteTimeUtc(path, written); // the mark counts as a change of the file
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // FAT/exFAT and some network drives cannot store it.
        }
    }

    /// <summary>For a file whose origin has been checked another way.</summary>
    public static void Clear(string path)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            File.Delete(Path.GetFullPath(path) + Stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // it only means one more check by Windows
        }
    }

    public static bool IsSet(string path)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var text = File.ReadAllText(Path.GetFullPath(path) + Stream);
            return text.Contains("ZoneId=3", StringComparison.OrdinalIgnoreCase) || text.Contains("ZoneId=4", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Marks everything unpacked from a marked archive, or a program inside it would lose the warning.</summary>
    public static void CopyToFolder(string archive, string folder)
    {
        if (!IsSet(archive))
            return;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            Set(file);
    }
}
