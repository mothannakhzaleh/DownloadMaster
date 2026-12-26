using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DownloadMaster.Services;

/// <summary>
/// Writes unexpected errors to a file in the data folder, so a crash leaves something to look at. Nothing is sent
/// anywhere. The part of an address after "?" and the user's folder name are left out: such a file gets shared.
/// </summary>
public static partial class CrashLog
{
    private const int MaxFiles = 10;
    private const int MaxChars = 64 * 1024;
    private const int MaxPerRun = 20;

    private static readonly object Lock = new();
    private static int _written;

    public static string Folder => Path.Combine(AppPaths.DataDir, "logs");

    [GeneratedRegex(@"(?<address>\bhttps?://[^\s?#""'<>]+)[?#][^\s""'<>]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressDetailsRegex();

    // https://user:password@host
    [GeneratedRegex(@"\b(?<scheme>https?://)[^\s/@""'<>]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressLoginRegex();

    /// <summary>Errors that end the program, and those of background work nobody waited for.</summary>
    public static void Install(string program)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(program, "crash", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // Mostly a connection that broke after its download was over; not worth a file each.
            if (e.Exception.Flatten().InnerExceptions.Any(x => x is not (OperationCanceledException or IOException or System.Net.Http.HttpRequestException
                    or System.Net.Sockets.SocketException or ObjectDisposedException)))
                Write(program, "background", e.Exception);
        };
    }

    /// <summary>Returns the file, or null when it could not be written. Never throws.</summary>
    public static string? Write(string program, string kind, Exception? error)
    {
        try
        {
            lock (Lock)
            {
                if (_written >= MaxPerRun)
                    return null;
                _written++;

                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{kind}.txt");
                var text = new StringBuilder()
                    .AppendLine($"{program} {AppUpdateChecker.CurrentVersion} (build {AppUpdateChecker.CurrentBuild}), {kind}")
                    .AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}, running for {DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime:d\\.hh\\:mm\\:ss}")
                    .AppendLine($"{RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}")
                    .AppendLine()
                    .AppendLine(Clean(error?.ToString() ?? "unknown error"));
                AtomicFile.WriteAllText(path, text.ToString());

                foreach (var old in Files().Skip(MaxFiles))
                    File.Delete(old);
                return path;
            }
        }
        catch
        {
            return null; // the program is failing already
        }
    }

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<string> Files()
    {
        try
        {
            return Directory.Exists(Folder)
                ? Directory.GetFiles(Folder, "*.txt").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string Clean(string text)
    {
        text = text.Length > MaxChars ? text[..MaxChars] + "…" : text;
        text = AddressLoginRegex().Replace(text, "${scheme}");
        text = AddressDetailsRegex().Replace(text, "${address}?…");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 3
            ? text.Replace(home, "~", OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
            : text;
    }
}
