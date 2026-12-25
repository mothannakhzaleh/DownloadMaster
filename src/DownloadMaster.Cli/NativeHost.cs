using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DownloadMaster.Services;
using DownloadMaster.Services.Bridge;

namespace DownloadMaster.Cli;

/// <summary>
/// Native messaging: the browser starts this program and exchanges length-prefixed JSON with it over
/// stdin/stdout. It passes the extension's requests to the app's local bridge, for browsers or security
/// software that block extensions from reaching 127.0.0.1, and can start the app.
/// <para>
/// Request {"id":1,"method":"GET|POST","path":"/status","body":{…}} → {"id":1,"status":200,"body":{…}};
/// status 0 = the app is not running. {"id":1,"method":"START"} starts the desktop app.
/// </para>
/// </summary>
public static class NativeHost
{
    public const string HostName = "com.downloadmaster.bridge";
    public const string FirefoxExtensionId = "downloadmaster@mothannakh";
    private const int MaxMessageBytes = 1024 * 1024;

    // Only what the extension uses; never /activate, which takes command lines.
    private static readonly HashSet<string> AllowedPaths = ["/status", "/download", "/media-stream", "/cookies", "/instagram/collect"];

    /// <summary>
    /// The extension's origin when a browser started us (Chromium passes chrome-extension://id/, Firefox the
    /// manifest path and the extension id), else null.
    /// </summary>
    public static string? OriginFromArguments(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal))
            return args[0].TrimEnd('/');
        return args.Count >= 2 && Path.GetFileName(args[0]) == $"{HostName}.json" && args[1] == FirefoxExtensionId
            ? "moz-extension://" + FirefoxExtensionId.Replace('@', '.')
            : null;
    }

    public static async Task<int> RunAsync(string origin, Stream input, Stream output, CancellationToken ct, Uri? bridge = null)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = bridge ?? new Uri($"http://127.0.0.1:{LocalBridgeServer.Port}"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        using var writeLock = new SemaphoreSlim(1, 1);
        var pending = new List<Task>();
        while (await ReadMessageAsync(input, ct) is { } message)
        {
            pending.RemoveAll(t => t.IsCompleted);
            pending.Add(AnswerAsync(message));
        }

        await Task.WhenAll(pending);
        return ExitCodes.Ok;

        async Task AnswerAsync(byte[] message)
        {
            var reply = await HandleAsync(http, origin, message, ct);
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            await writeLock.WaitAsync(ct);
            try
            {
                await output.WriteAsync(length, ct);
                await output.WriteAsync(bytes, ct);
                await output.FlushAsync(ct);
            }
            finally
            {
                writeLock.Release();
            }
        }
    }

    /// <summary>One message, or null at the end of the stream or when it is not a sane message.</summary>
    private static async Task<byte[]?> ReadMessageAsync(Stream input, CancellationToken ct)
    {
        var header = new byte[4];
        if (await input.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, ct) < 4)
            return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length is 0 or > MaxMessageBytes)
            return null;
        var body = new byte[length];
        return await input.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, ct) == body.Length ? body : null;
    }

    private static async Task<JsonObject> HandleAsync(HttpClient http, string origin, byte[] message, CancellationToken ct)
    {
        JsonNode? id = null;
        try
        {
            if (JsonNode.Parse(message) is not JsonObject request)
                return Reply(null, 400, error: "Invalid message");
            id = request["id"]?.DeepClone();
            var method = (string?)request["method"];
            if (method == "START")
                return await StartAppAsync(http, id, ct);

            var path = (string?)request["path"] ?? string.Empty;
            if (method is not ("GET" or "POST") || !AllowedPaths.Contains(path.Split('?')[0]))
                return Reply(id, 404, error: "Unknown request");

            using var relay = new HttpRequestMessage(new HttpMethod(method), "/api/v1" + path);
            // Only relayed requests count as the extension; our own "is it running" checks do not.
            relay.Headers.TryAddWithoutValidation("Origin", origin);
            if (method == "POST")
                relay.Content = new StringContent(request["body"]?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(relay, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            return Reply(id, (int)response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
        }
        catch (HttpRequestException)
        {
            return Reply(id, 0, error: "DownloadMaster is not running");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Reply(id, 0, error: "DownloadMaster did not answer");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return Reply(id, 400, error: "Invalid message");
        }
    }

    private static JsonObject Reply(JsonNode? id, int status, JsonNode? body = null, string? error = null)
    {
        var reply = new JsonObject { ["id"] = id, ["status"] = status, ["body"] = body };
        if (error is not null)
            reply["error"] = error;
        return reply;
    }

    private static async Task<JsonObject> StartAppAsync(HttpClient http, JsonNode? id, CancellationToken ct)
    {
        if (await IsRunningAsync(http, ct))
            return Reply(id, 200);

        var app = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "DownloadMaster.exe" : "DownloadMaster");
        if (!File.Exists(app))
            return Reply(id, 0, error: "The DownloadMaster app is not next to the command-line tool");

        try
        {
            // Browsers on Windows end everything a native host started when the host exits;
            // Explorer starts the app as its own child instead.
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") : app)
            {
                UseShellExecute = false,
                // stdout belongs to the browser's messages: the app must not write into it.
                RedirectStandardOutput = !OperatingSystem.IsWindows(),
                RedirectStandardError = !OperatingSystem.IsWindows(),
                RedirectStandardInput = !OperatingSystem.IsWindows()
            };
            if (OperatingSystem.IsWindows())
                start.ArgumentList.Add(app);
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Reply(id, 0, error: $"Could not start DownloadMaster: {ex.Message}");
        }

        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(500, ct);
            if (await IsRunningAsync(http, ct))
                return Reply(id, 200);
        }

        return Reply(id, 0, error: "DownloadMaster did not start in time");
    }

    private static async Task<bool> IsRunningAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            var status = await http.GetFromJsonAsync("/api/v1/status", BridgeJsonContext.Default.BridgeStatus, limit.Token);
            return status?.App == "DownloadMaster";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    // ---- registration ------------------------------------------------------------------------

    private static readonly string[] WindowsChromiumKeys =
    [
        @"Software\Google\Chrome\NativeMessagingHosts",
        @"Software\Microsoft\Edge\NativeMessagingHosts",
        @"Software\Chromium\NativeMessagingHosts",
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts"
    ];

    private const string WindowsFirefoxKey = @"Software\Mozilla\NativeMessagingHosts";

    /// <summary>
    /// The id Chromium gives an unpacked extension: the first 16 bytes of the SHA-256 of its folder path,
    /// each hex digit written as a letter from a to p.
    /// </summary>
    public static string UnpackedExtensionId(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows() && path.Length > 1 && path[1] == ':')
            path = char.ToUpperInvariant(path[0]) + path[1..];
        var hash = SHA256.HashData(OperatingSystem.IsWindows() ? Encoding.Unicode.GetBytes(path) : Encoding.UTF8.GetBytes(path));
        return string.Concat(hash.Take(16).Select(b => $"{(char)('a' + (b >> 4))}{(char)('a' + (b & 15))}"));
    }

    public static bool IsExtensionId(string id) => id.Length == 32 && id.All(c => c is >= 'a' and <= 'p');

    public static int Install(IReadOnlyList<string> extensionIds)
    {
        var program = Environment.ProcessPath;
        if (program is null || Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Run the published downloadmaster-cli program (not 'dotnet downloadmaster-cli.dll'): browsers start it by its path.");
            return ExitCodes.Failed;
        }

        // The copy the app installs with "Load unpacked", plus the ids given on the command line.
        var ids = extensionIds.Append(UnpackedExtensionId(Path.Combine(AppPaths.DataDir, "browser-extension"))).Distinct().ToList();
        foreach (var (path, json) in Manifests(program, ids))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, json);
            Console.WriteLine($"Wrote {path}");
        }

        if (OperatingSystem.IsWindows())
            RegisterOnWindows();
        Console.WriteLine("Registered for the extension ids: " + string.Join(", ", ids.Append(FirefoxExtensionId)));
        Console.WriteLine("Turn on \"Connect through the native helper\" in the extension's popup to use it.");
        return ExitCodes.Ok;
    }

    public static int Uninstall()
    {
        foreach (var (path, _) in Manifests("downloadmaster-cli", []))
        {
            if (!File.Exists(path))
                continue;
            File.Delete(path);
            Console.WriteLine($"Removed {path}");
        }

        if (OperatingSystem.IsWindows() && !AppPaths.IsSandboxed)
        {
            foreach (var key in WindowsChromiumKeys.Append(WindowsFirefoxKey))
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{key}\{HostName}", throwOnMissingSubKey: false);
        }

        Console.WriteLine("The native helper is no longer registered.");
        return ExitCodes.Ok;
    }

    private static string ManifestDir => Path.Combine(AppPaths.DataDir, "native-host");

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterOnWindows()
    {
        // Sandboxed runs (tests) never touch the user's registry.
        if (AppPaths.IsSandboxed)
            return;

        foreach (var parent in WindowsChromiumKeys)
            Set(parent, "chrome");
        Set(WindowsFirefoxKey, "firefox");

        static void Set(string parent, string browser)
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{parent}\{HostName}");
            key.SetValue(null, Path.Combine(ManifestDir, browser, $"{HostName}.json"));
        }
    }

    /// <summary>Manifest files to write: in the data folder on Windows, in the browsers' own folders elsewhere.</summary>
    private static IEnumerable<(string Path, string Json)> Manifests(string program, IReadOnlyList<string> ids)
    {
        var chromium = Manifest(program, "allowed_origins", ids.Select(id => $"chrome-extension://{id}/"));
        var firefox = Manifest(program, "allowed_extensions", [FirefoxExtensionId]);
        var file = $"{HostName}.json";
        if (OperatingSystem.IsWindows() || AppPaths.IsSandboxed)
        {
            yield return (Path.Combine(ManifestDir, "chrome", file), chromium);
            yield return (Path.Combine(ManifestDir, "firefox", file), firefox);
            yield break;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var mac = OperatingSystem.IsMacOS();
        var root = mac ? Path.Combine(home, "Library", "Application Support") : Path.Combine(home, ".config");
        string[] browsers = mac
            ? ["Google/Chrome", "Microsoft Edge", "Chromium", "BraveSoftware/Brave-Browser"]
            : ["google-chrome", "microsoft-edge", "chromium", "BraveSoftware/Brave-Browser"];
        foreach (var browser in browsers)
            yield return (Path.Combine(root, browser, "NativeMessagingHosts", file), chromium);
        yield return (mac
            ? Path.Combine(root, "Mozilla", "NativeMessagingHosts", file)
            : Path.Combine(home, ".mozilla", "native-messaging-hosts", file), firefox);
    }

    private static string Manifest(string program, string allowKey, IEnumerable<string> allowed) =>
        new JsonObject
        {
            ["name"] = HostName,
            ["description"] = "Connects the DownloadMaster extension to the DownloadMaster app",
            ["path"] = program,
            ["type"] = "stdio",
            [allowKey] = new JsonArray(allowed.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray())
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
