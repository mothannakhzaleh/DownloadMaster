using System.IO;
using System.Text.Json;
using DownloadMaster.Models;

namespace DownloadMaster.Services;

public static class FileDownloadStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Saves come from the progress ticker and the worker shutdown path; never interleave them.
    private static readonly object SaveLock = new();

    public static string StoreDirectory { get; } = Path.Combine(AppPaths.DataDir, "file-downloads");

    public static string GetStatePath(string itemId) => Path.Combine(StoreDirectory, $"{itemId}.json");

    public static bool ExistsForItem(string itemId)
    {
        var path = GetStatePath(itemId);
        if (!File.Exists(path))
            return false;

        try
        {
            var state = Load(itemId);
            return state is not null && File.Exists(state.PartPath);
        }
        catch
        {
            return false;
        }
    }

    public static FileDownloadState? Load(string itemId)
    {
        var path = GetStatePath(itemId);
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<FileDownloadState>(json);
        }
        catch (JsonException)
        {
            // A torn/corrupt state file cannot be trusted for offsets; start the file over.
            return null;
        }
    }

    /// <summary>Saved states of a link, newest first.</summary>
    public static IEnumerable<FileDownloadState> FindStates(string url)
    {
        if (!Directory.Exists(StoreDirectory))
            yield break;

        foreach (var file in new DirectoryInfo(StoreDirectory).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            FileDownloadState? state = null;
            try
            {
                var id = Path.GetFileNameWithoutExtension(file.Name);
                state = Load(id) is { } loaded && loaded.Id == id && string.Equals(loaded.Url, url, StringComparison.Ordinal) ? loaded : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // being written right now
            }

            if (state is not null)
                yield return state;
        }
    }

    /// <summary>
    /// The newest unfinished download of <paramref name="url"/> into <paramref name="folder"/> (and with
    /// <paramref name="fileName"/>, when given) whose partial file is still there and not in use by another
    /// program. Null when there is nothing to continue.
    /// </summary>
    public static FileDownloadState? FindResumable(string url, string folder, string? fileName)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var wantedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var state in FindStates(url))
        {
            try
            {
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(state.OutputPath)), wantedFolder, comparison)
                    || (fileName is not null && !string.Equals(Path.GetFileName(state.OutputPath), fileName, comparison)))
                    continue;

                // Exclusive open: fails when it is missing or the app is downloading into it right now.
                using var _ = new FileStream(state.PartPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // not usable: look further
            }
        }

        return null;
    }

    public static void Save(FileDownloadState state)
    {
        var json = JsonSerializer.Serialize(state, JsonOptions);
        var path = GetStatePath(state.Id);
        var temp = path + ".tmp";

        lock (SaveLock)
        {
            Directory.CreateDirectory(StoreDirectory);
            // Write-then-rename so a crash mid-save leaves the previous state intact.
            // The antivirus may hold the last one for a moment.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(temp, json);
                    File.Move(temp, path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 6)
                {
                    Thread.Sleep(50 * attempt);
                }
            }
        }
    }

    public static void Delete(string itemId)
    {
        var path = GetStatePath(itemId);
        lock (SaveLock)
        {
            if (File.Exists(path))
                File.Delete(path);
            TryDeleteFile(path + ".tmp");
        }
    }

    public static void DeleteStateAndPart(FileDownloadState state)
    {
        Delete(state.Id);
        TryDeleteFile(state.PartPath);
    }

    public static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try
        {
            File.Delete(path);
        }
        catch
        {
            // best effort
        }
    }
}
