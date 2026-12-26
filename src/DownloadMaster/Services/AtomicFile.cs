using System.IO;
using System.Text;

namespace DownloadMaster.Services;

/// <summary>
/// Replaces a file as a whole: the new content is on the disk before it takes the old one's place, so a
/// crash or power cut leaves either version, never half of one. On macOS and Linux only the user may read it.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string text)
    {
        var temp = path + ".tmp";
        File.Delete(temp); // the mode below only applies to a new file
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(temp, options))
        {
            file.Write(Encoding.UTF8.GetBytes(text));
            file.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>For a private file another program wrote. Windows keeps the user's folders private by itself.</summary>
    public static void MakePrivate(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not ours to change
        }
    }
}
