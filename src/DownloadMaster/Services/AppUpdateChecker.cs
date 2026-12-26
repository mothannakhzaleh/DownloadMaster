using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DownloadMaster.Services;

/// <param name="Tools">Number of the tool set (yt-dlp, FFmpeg, Deno) it needs, see packaging/toolset.txt; 0: not stated.</param>
public sealed record AppRelease(string Version, int Build, int Tools = 0);

/// <summary>
/// Is a newer DownloadMaster out? Reads the small "version.json" of the latest release. It only tells;
/// <see cref="AppUpdater"/> installs when the user asks for it. Releases are compared by the number of the run that built them, because the
/// version alone does not say whether 2.0.0-nightly.21 came before or after 2.0.0.
/// </summary>
public sealed partial class AppUpdateChecker
{
    private readonly string _repository;
    private readonly int _build;

    /// <param name="repository">Address of the project; default: the one this program was built from.</param>
    /// <param name="build">Build number of the running program; default: its own.</param>
    public AppUpdateChecker(string? repository = null, int? build = null)
    {
        _repository = (repository ?? Repository).TrimEnd('/');
        _build = build ?? CurrentBuild;
    }

    [GeneratedRegex(@"^[0-9][0-9A-Za-z.\-]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    /// <summary>With the nightly number, without the commit: 2.0.0-nightly.21.</summary>
    public static string CurrentVersion { get; } =
        typeof(AppUpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    /// <summary>0 for a program that was not built by the release workflow; it is never told about updates.</summary>
    public static int CurrentBuild { get; } = int.TryParse(Metadata("BuildNumber"), out var build) ? build : 0;

    private static string Repository { get; } = Metadata("Repository") ?? "https://github.com/mothannakhzaleh/DownloadMaster";

    /// <summary>Where the user gets the new version. Fixed, never taken from what was downloaded.</summary>
    public string DownloadPage => _repository + "/releases/latest";

    internal string LatestFiles => _repository + "/releases/latest/download";

    /// <summary>The latest release when it is newer than this program, else null. Throws when it cannot be read.</summary>
    public async Task<AppRelease?> CheckAsync(CancellationToken ct = default)
    {
        if (_build <= 0)
            return null;

        string text;
        try
        {
            text = await DownloadHttp.ReadTextAsync($"{LatestFiles}/version.json", 4096, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // a release from before this file, or one that is just being replaced
        }

        return ReadNewer(text);
    }

    /// <summary>What a version.json says, when that is newer than this program.</summary>
    internal AppRelease? ReadNewer(string text)
    {
        using var json = JsonDocument.Parse(text);
        return json.RootElement is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } version && VersionRegex().IsMatch(version)
            && root.TryGetProperty("build", out var b) && b.ValueKind == JsonValueKind.Number && b.TryGetInt32(out var build)
            && build > _build
            ? new AppRelease(version, build, root.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var tools) ? tools : 0)
            : null;
    }

    /// <summary>Shortly after the start and then once a day, while <paramref name="enabled"/> says so.</summary>
    public async Task RunDailyAsync(Func<bool> enabled, Action<AppRelease> onNewer, CancellationToken ct)
    {
        if (_build <= 0)
            return;

        try
        {
            var wait = TimeSpan.FromSeconds(15);
            while (true)
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
                wait = TimeSpan.FromDays(1);
                if (!enabled())
                    continue;

                try
                {
                    if (await CheckAsync(ct).ConfigureAwait(false) is { } release)
                        onNewer(release);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    wait = TimeSpan.FromHours(1); // offline
                }
            }
        }
        catch (OperationCanceledException)
        {
            // closing
        }
    }

    private static string? Metadata(string key) =>
        typeof(AppUpdateChecker).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } value ? value : null;
}
