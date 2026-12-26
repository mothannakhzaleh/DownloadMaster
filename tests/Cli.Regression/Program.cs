// Regressions for downloadmaster-cli, the /d /p /f /n launch switches and the remote-control server.
// Exit code 0 = all checks passed, 1 = a check failed (CI friendly).
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using DownloadEngine.Regression;
using DownloadMaster.Cli;
using DownloadMaster.Models;
using DownloadMaster.Services;
using DownloadMaster.Services.Bridge;
using DownloadMaster.Services.CommandLine;
using DownloadMaster.Services.Queue;
using DownloadMaster.Services.Remote;

var repoRoot = FindRepoRoot();
var runDir = Path.Combine(repoRoot, "test-output", "cli-regression", $"run-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}");
var dataDir = Path.Combine(runDir, "data");
var saveDir = Path.Combine(runDir, "downloads");
Directory.CreateDirectory(dataDir);
Directory.CreateDirectory(saveDir);
// Before AppPaths is touched: settings and resume state stay inside test-output.
Environment.SetEnvironmentVariable(AppPaths.DataDirVariable, dataDir);
Console.WriteLine($"CLI regression output: {runDir}");

var failures = new List<string>();
var passed = 0;
await using var files = new RangeServer();

// ---- launch switches ---------------------------------------------------------------------

await Run("classic /d /p /f /n switches", () =>
{
    var o = LaunchOptions.Parse(["/d", "https://example.com/a.zip", "/p", @"C:\Down loads", "/f", "b.zip", "/n"]);
    Check(o.Url == "https://example.com/a.zip", $"url {o.Url}");
    Check(o.Folder == @"C:\Down loads", $"folder {o.Folder}");
    Check(o.FileName == "b.zip", $"name {o.FileName}");
    Check(o.NoConfirm && !o.ResumeAll && o.HasWork, "flags");
    return Task.CompletedTask;
});

await Run("long switches, bare URL, /s and unknown switches", () =>
{
    var o = LaunchOptions.Parse(["--url", "http://x.test/v", "--no-confirm", "--minimized"]);
    Check(o.Url == "http://x.test/v" && o.NoConfirm && o.StartMinimized, "long form");
    var bare = LaunchOptions.Parse(["https://example.com/page"]);
    Check(bare.Url == "https://example.com/page" && !bare.NoConfirm, "bare url");
    var s = LaunchOptions.Parse(["/s"]);
    Check(s.ResumeAll && s.Url is null && s.HasWork, "/s");
    var odd = LaunchOptions.Parse(["/home/me", "/d", "ftp://x"]);
    Check(odd.Url is null && odd.Ignored.Count == 2, $"a path is not a switch, ftp refused (ignored {odd.Ignored.Count})");
    var round = LaunchOptions.Parse(LaunchOptions.Build("https://e.test/f.iso", "/tmp/x", "f.iso", noConfirm: true));
    Check(round.Url == "https://e.test/f.iso" && round.Folder == "/tmp/x" && round.FileName == "f.iso" && round.NoConfirm, "Build round trip");
    return Task.CompletedTask;
});

// ---- CLI argument parsing -----------------------------------------------------------------

await Run("CLI arguments", () =>
{
    var a = CliArguments.Parse(["get", "https://e.test/f.zip", "-o", "out", "-c", "4", "--limit", "500", "-H", "Cookie: a=b", "--sha256"]);
    Check(a.Command == "get" && a.Url == "https://e.test/f.zip" && a.Output == "out", "basic");
    Check(a.Connections == 4 && a.LimitKbps == 500 && a.Sha256 && a.Headers["Cookie"] == "a=b", "options");
    var s = CliArguments.Parse(["serve", "--network", "-p", "5000"]);
    Check(s.Network && s.Port == 5000 && s.Url is null, "serve");
    ExpectUsage(["get"], "get without a link");
    ExpectUsage(["get", "ftp://x/y"], "non-http link");
    ExpectUsage(["get", "https://e.test/a", "--bogus"], "unknown option");
    ExpectUsage(["get", "https://e.test/a", "-c", "99"], "connections out of range");
    ExpectUsage(["serve", "https://e.test/a"], "serve with a link");
    ExpectUsage(["fly"], "unknown command");
    ExpectUsage(["pause"], "pause without an id");
    ExpectUsage(["pause", "../x1"], "pause with a bad id");
    ExpectUsage(["native-host"], "native-host without install/uninstall");
    ExpectUsage(["native-host", "install", "--extension-id", "nope"], "bad extension id");
    ExpectUsage(["list", "--fingerprint", "abc"], "bad fingerprint");
    ExpectUsage(["serve", "--link-host", "a/b"], "bad link host");
    return Task.CompletedTask;
});

// ---- remote security rules ----------------------------------------------------------------

await Run("save-folder confinement and file names", () =>
{
    var root = Path.Combine(runDir, "root");
    Check(RemoteSecurity.ResolveFolder(root, null) == Path.GetFullPath(root), "empty = root");
    Check(RemoteSecurity.ResolveFolder(root, "ISOs/Linux") == Path.GetFullPath(Path.Combine(root, "ISOs", "Linux")), "sub-folder");
    foreach (var bad in new[] { "..", "../x", "a/../../x", "a/./b", "/etc", "\\\\server\\share", "C:\\Windows", "C:x" })
        Check(RemoteSecurity.ResolveFolder(root, bad) is null, $"'{bad}' must be refused");
    Check(RemoteSecurity.CleanFileName("../../evil.exe") == "evil.exe", "path parts stripped");
    Check(RemoteSecurity.CleanFileName(@"..\..\evil.exe") == "evil.exe", "windows path parts stripped");
    Check(RemoteSecurity.CleanFileName("  ..  ") is null, "dots only");
    Check(RemoteSecurity.NewToken().Length == 32 && RemoteSecurity.NewToken() != RemoteSecurity.NewToken(), "token");
    Check(RemoteSecurity.TokenMatches("abc", "abc") && !RemoteSecurity.TokenMatches("abd", "abc") && !RemoteSecurity.TokenMatches(null, "abc"), "token compare");
    return Task.CompletedTask;
});

// ---- remote server over real sockets (loopback) -------------------------------------------

var token = RemoteSecurity.NewToken();
var settings = new SettingsService();
settings.Load();
settings.Current.FileDownloadConnections = 4;
var manager = new DownloadManager(settings) { ComputeChecksums = false };
var host = new ManagerRemoteHost(manager, settings, saveDir);
using var remote = new RemoteServer(host, token, headless: true);
Check(remote.TryStart(0, onNetwork: false, out var startError), $"server start: {startError}");
using var anon = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{remote.Port}/") };
using var paired = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{remote.Port}/") };
paired.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

await Run("page is public, API needs the token", async () =>
{
    using var page = await anon.GetAsync("/");
    Check(page.StatusCode == HttpStatusCode.OK && (await page.Content.ReadAsStringAsync()).Contains("DownloadMaster"), "page");
    Check(page.Headers.TryGetValues("Content-Security-Policy", out _) || page.Content.Headers.Contains("Content-Security-Policy")
          || (await RawHeaders(remote.Port, "/")).Contains("Content-Security-Policy"), "CSP header");
    using var none = await anon.GetAsync("api/v1/downloads");
    Check(none.StatusCode == HttpStatusCode.Unauthorized, $"no token → {(int)none.StatusCode}");
    using var wrong = new HttpRequestMessage(HttpMethod.Get, "api/v1/downloads");
    wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token[..^1] + "x");
    using var wrongResponse = await anon.SendAsync(wrong);
    Check(wrongResponse.StatusCode == HttpStatusCode.Unauthorized, $"wrong token → {(int)wrongResponse.StatusCode}");
    using var ok = await paired.GetAsync("api/v1/downloads");
    Check(ok.StatusCode == HttpStatusCode.OK, $"paired → {(int)ok.StatusCode}");
    using var info = await paired.GetAsync("api/v1/info");
    Check((await info.Content.ReadAsStringAsync()).Contains("\"headless\":true"), "info");
});

await Run("cross-site origin refused, bad bodies refused", async () =>
{
    using var cross = new HttpRequestMessage(HttpMethod.Get, "api/v1/downloads");
    cross.Headers.Add("Origin", "http://evil.test");
    using var crossResponse = await paired.SendAsync(cross);
    Check(crossResponse.StatusCode == HttpStatusCode.Forbidden, $"cross origin → {(int)crossResponse.StatusCode}");
    using var same = new HttpRequestMessage(HttpMethod.Get, "api/v1/downloads");
    same.Headers.Add("Origin", $"http://127.0.0.1:{remote.Port}");
    using var sameResponse = await paired.SendAsync(same);
    Check(sameResponse.StatusCode == HttpStatusCode.OK, $"same origin → {(int)sameResponse.StatusCode}");

    using var escape = await paired.PostAsJsonAsync("api/v1/downloads", new RemoteAddRequest { Url = files.Url("/x.bin"), Folder = "../outside" }, RemoteJsonContext.Default.RemoteAddRequest);
    Check(escape.StatusCode == HttpStatusCode.BadRequest, $"folder escape → {(int)escape.StatusCode}");
    using var notHttp = await paired.PostAsJsonAsync("api/v1/downloads", new RemoteAddRequest { Url = "file:///etc/passwd" }, RemoteJsonContext.Default.RemoteAddRequest);
    Check(notHttp.StatusCode == HttpStatusCode.BadRequest, $"file:// → {(int)notHttp.StatusCode}");
    using var garbage = await paired.PostAsync("api/v1/downloads", new StringContent("{not json", Encoding.UTF8, "application/json"));
    Check(garbage.StatusCode == HttpStatusCode.BadRequest, $"bad json → {(int)garbage.StatusCode}");
    using var unknown = await paired.PostAsync("api/v1/downloads/nope/pause", null);
    Check(unknown.StatusCode == HttpStatusCode.NotFound, $"unknown id → {(int)unknown.StatusCode}");
});

await Run("headless queue downloads into a confined sub-folder", async () =>
{
    var data = MakeData(3 * 1024 * 1024 + 77, seed: 7);
    files.Files["/remote.bin"] = data;
    using var added = await paired.PostAsJsonAsync("api/v1/downloads",
        new RemoteAddRequest { Url = files.Url("/remote.bin"), Folder = "Remote/Sub", Name = "../renamed.bin" },
        RemoteJsonContext.Default.RemoteAddRequest);
    Check(added.StatusCode == HttpStatusCode.Created, $"add → {(int)added.StatusCode} {await added.Content.ReadAsStringAsync()}");
    var row = await added.Content.ReadFromJsonAsync(RemoteJsonContext.Default.RemoteDownload);
    Check(row is { Kind: "file" }, "guessed as a plain file");

    RemoteDownload? done = null;
    for (var i = 0; i < 150 && done is null; i++)
    {
        await Task.Delay(100);
        var list = await paired.GetFromJsonAsync("api/v1/downloads", RemoteJsonContext.Default.ListRemoteDownload) ?? [];
        done = list.FirstOrDefault(d => d.Id == row!.Id && d.Status is "Completed" or "Failed");
    }

    Check(done?.Status == "Completed", $"status {done?.Status ?? "timeout"} {done?.StatusText}");
    var expected = Path.Combine(saveDir, "Remote", "Sub", "renamed.bin");
    Check(File.Exists(expected), $"file at {expected}");
    Check(File.Exists(expected) && Sha(File.ReadAllBytes(expected)) == Sha(data), "content matches");
    Check(done?.FileName == "renamed.bin", $"API shows the file name only ({done?.FileName})");

    using var removed = await paired.DeleteAsync($"api/v1/downloads/{row!.Id}");
    Check(removed.StatusCode == HttpStatusCode.OK, "remove");
    var after = await paired.GetFromJsonAsync("api/v1/downloads", RemoteJsonContext.Default.ListRemoteDownload) ?? [];
    Check(after.All(d => d.Id != row.Id), "removed from the list");
});

await Run("wrong tokens lock the client out", async () =>
{
    // A separate server so the lockout doesn't affect the checks above.
    using var locked = new RemoteServer(host, RemoteSecurity.NewToken());
    Check(locked.TryStart(0, false, out _), "start");
    using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{locked.Port}/") };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "0123456789abcdef0123456789abcdef");
    var codes = new List<int>();
    for (var i = 0; i < 12; i++)
    {
        using var r = await client.GetAsync("api/v1/downloads");
        codes.Add((int)r.StatusCode);
    }

    Check(codes.Take(10).All(c => c == 401), $"first ten 401 ({string.Join(",", codes)})");
    Check(codes.Skip(10).All(c => c == 429), "then 429");

    using var tokenless = new RemoteServer(host, token);
    Check(tokenless.TryStart(0, false, out _), "start");
    for (var i = 0; i < 15; i++)
        (await anon.GetAsync($"http://127.0.0.1:{tokenless.Port}/api/v1/info")).Dispose();
    using var still = await paired.GetAsync($"http://127.0.0.1:{tokenless.Port}/api/v1/info");
    Check(still.StatusCode == HttpStatusCode.OK, "requests without a token lock nobody out");

    // Idle connections from one address are limited, and leave room again when they close.
    var idle = new List<System.Net.Sockets.TcpClient>();
    for (var i = 0; i < 40; i++)
    {
        var c = new System.Net.Sockets.TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, tokenless.Port);
        idle.Add(c);
    }

    await Task.Delay(300);
    var open = idle.Count(c => !(c.Client.Poll(0, System.Net.Sockets.SelectMode.SelectRead) && c.Available == 0));
    idle.ForEach(c => c.Dispose());
    Check(open <= 16, $"{open} idle connections kept");
    await UntilAsync(async () => { try { using var r = await paired.GetAsync($"http://127.0.0.1:{tokenless.Port}/api/v1/info"); return r.IsSuccessStatusCode; } catch (HttpRequestException) { return false; } }, 5);
});

await Run("extension cookie relay (Instagram sync for Chrome/Edge)", async () =>
{
    var sample = new BridgeCookiesRequest
    {
        Domain = "instagram.com",
        Cookies =
        [
            new BridgeCookie { Name = "sessionid", Value = "123%3Aabc", Domain = ".instagram.com", Path = "/", Secure = true, HttpOnly = true, ExpirationDate = 1900000000 },
            new BridgeCookie { Name = "csrftoken", Value = "tok", Domain = ".instagram.com", Path = "/", Secure = true, ExpirationDate = 1900000000 },
            new BridgeCookie { Name = "bad", Value = "a\tb", Domain = ".instagram.com" }
        ]
    };

    Check(!ExtensionCookieRelay.Deliver(sample), "refused when no sync is waiting");
    Check(await ExtensionCookieRelay.WaitAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None) is null, "times out");

    var wait = ExtensionCookieRelay.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
    Check(!ExtensionCookieRelay.Deliver(new BridgeCookiesRequest { Domain = "example.com", Cookies = sample.Cookies }), "other domains refused");
    Check(ExtensionCookieRelay.Deliver(sample), "accepted while waiting");
    var got = await wait;
    Check(got?.Cookies.Count == 3, "cookies handed over");
    Check(!ExtensionCookieRelay.Deliver(sample), "only once per sync");

    var text = ExtensionCookieRelay.ToNetscape(got!.Cookies);
    Check(InstagramCookieSession.ValidateCookiesContent(text), "valid Instagram cookies.txt");
    Check(!text.Contains("\tbad\t"), "cookies with tabs/newlines dropped");
    var path = Path.Combine(runDir, "ig-cookies.txt");
    await File.WriteAllTextAsync(path, text);
    var header = InstagramCookieFileReader.BuildCookieHeader(path);
    Check(header.Contains("sessionid=123%3Aabc") && header.Contains("csrftoken=tok"), $"http-only sessionid is readable ({header})");
});

await Run("bridge /api/v1/cookies route", async () =>
{
    using var bridge = new LocalBridgeServer(() => new BridgeStatus());
    bridge.CookiesReceived = ExtensionCookieRelay.Deliver;
    if (!bridge.TryStart(out var error))
    {
        // The real app holds port 45780 on a dev PC; CI runs this check.
        Console.WriteLine($"       (skipped: {error})");
        return;
    }

    // Exactly what background.js sends.
    const string body = """
        {"domain":"instagram.com","cookies":[{"name":"sessionid","value":"42%3Axyz","domain":".instagram.com","path":"/","secure":true,"httpOnly":true,"hostOnly":false,"expirationDate":1900000000}]}
        """;
    using var http = new HttpClient();
    async Task<int> Post(string? origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{LocalBridgeServer.Port}/api/v1/cookies")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request);
        return (int)response.StatusCode;
    }

    async Task Status(string query, string? origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{LocalBridgeServer.Port}/api/v1/status{query}");
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        using var _ = await http.SendAsync(request);
    }

    await Status("?ext=2.0.2", "chrome-extension://abc");
    Check(bridge.ExtensionVersion == "2.0.2", $"extension version recorded ({bridge.ExtensionVersion})");
    ExtensionCookieRelay.ExtensionVersion = () => bridge.ExtensionVersion;
    Check(ExtensionCookieRelay.ExtensionSupportsSync(), "2.0.2 supports sync");
    await Status("", "chrome-extension://abc");
    Check(bridge.ExtensionVersion is null && !ExtensionCookieRelay.ExtensionSupportsSync(), "an old extension (no ?ext) does not");
    await Status("?ext=%3Cscript%3E", "chrome-extension://abc");
    Check(bridge.ExtensionVersion is null, "junk versions ignored");

    Check(await Post(null) == 403, "a plain local process may not send cookies");
    Check(await Post("https://evil.example") == 403, "a web page may not send cookies");
    Check(await Post("chrome-extension://abc") == 409, "refused while no sync waits");

    var wait = ExtensionCookieRelay.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
    Check(await Post("chrome-extension://abc") == 202, "accepted while a sync waits");
    var got = await wait;
    Check(got?.Cookies is [{ Name: "sessionid", Value: "42%3Axyz", HttpOnly: true, ExpirationDate: 1900000000 }], "parsed cookie");
});

await Run("only trusted extensions may connect", async () =>
{
    var allowed = new List<string>();
    var trust = new ExtensionTrust(() => allowed);
    var unpacked = ExtensionTrust.UnpackedExtensionId(Path.Combine(AppPaths.DataDir, "browser-extension"));
    Check(trust.IsTrusted("chrome-extension://" + ExtensionTrust.ChromeWebStoreId), "the store's extension");
    Check(trust.IsTrusted("chrome-extension://" + unpacked), "the copy the app installs");
    Check(trust.IsTrusted(NativeHost.OriginFromArguments(["/x/com.downloadmaster.bridge.json", NativeHost.FirefoxExtensionId])!), "Firefox through the native helper");

    const string stranger = "chrome-extension://abcdefghijklmnopabcdefghijklmnop";
    Check(!trust.IsTrusted(stranger), "a stranger is not trusted");
    using var bridge = new LocalBridgeServer(() => new BridgeStatus()) { Trust = trust };
    var asked = new List<string>();
    var downloads = 0;
    bridge.ApprovalNeeded += asked.Add;
    bridge.DownloadRequested += _ => downloads++;
    if (!bridge.TryStart(out var error))
    {
        Console.WriteLine($"       (skipped: {error})");
        return;
    }

    using var http = new HttpClient();
    async Task<int> Post(string? origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{LocalBridgeServer.Port}/api/v1/download")
        {
            Content = new StringContent("""{"url":"https://example.com/a.zip"}""", Encoding.UTF8, "application/json")
        };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request);
        return (int)response.StatusCode;
    }

    Check(await Post(stranger) == 403 && await Post(stranger) == 403 && downloads == 0, "a stranger is refused");
    Check(asked is [stranger], $"the user is asked once ({asked.Count})");
    Check(bridge.LastExtensionContactUtc is null, "a refused extension does not count as connected");
    Check(await Post("https://evil.example") == 403 && asked.Count == 1, "a web page is refused without a question");

    // A status check as Chrome sends it: no Origin.
    async Task<int> Status(string query, string site, string mode = "cors")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{LocalBridgeServer.Port}/api/v1/status{query}");
        request.Headers.Add("Sec-Fetch-Site", site);
        request.Headers.Add("Sec-Fetch-Mode", mode);
        using var response = await http.SendAsync(request);
        return (int)response.StatusCode;
    }

    var other = "chrome-extension://" + new string('b', 32);
    Check(await Status("?ext=2.4.3&from=" + Uri.EscapeDataString(other), "cross-site", "no-cors") == 200 && asked.Count == 1, "a web page cannot make the app ask");
    Check(await Status("?ext=2.4.3&from=" + Uri.EscapeDataString("chrome-extension://a b<c>"), "none") == 200 && asked.Count == 1, "nor can odd text");
    Check(bridge.ExtensionVersion == "2.4.3", "counts as an extension, though not which one");
    Check(await Status("?ext=2.4.3&from=" + Uri.EscapeDataString(other), "none") == 403 && asked is [stranger, var second] && second == other, "asks at the first contact");
    Check(await Status("?ext=2.4.2", "none") == 200 && bridge.ExtensionVersion == "2.4.2" && bridge.LastExtensionContactUtc is not null, "older extensions still show as connected");
    Check(await Status("?ext=9.9.9", "cross-site") == 200 && bridge.ExtensionVersion == "2.4.2", "a web page does not count as the extension");
    allowed.Add(stranger);
    Check(await Post(stranger) == 202 && downloads == 1, "works once allowed");
});

await Run("yt-dlp arguments: file type, names, no login on the command line", () =>
{
    static DownloadItem Video(string format, string title) => new()
    {
        Url = "https://example.com/watch?v=1", Title = title, Format = format, Quality = "720p", SaveFolder = Path.Combine("root", "100% mine"),
        RequestHeaders = new Dictionary<string, string> { ["Cookie"] = "session=secret; it='s", ["User-Agent"] = "UA \"x\"", ["Bad"] = "a\nb" }
    };
    static string After(IReadOnlyList<string> args, string name) => args[args.ToList().IndexOf(name) + 1];

    var settings = new AppSettings();
    var mp3 = YtDlpService.BuildDownloadArguments(Video("mp3", "Song"), settings);
    Check(mp3.Contains("--extract-audio") && After(mp3, "--audio-format") == "mp3", "MP3 extracts the audio");
    Check(After(YtDlpService.BuildDownloadArguments(Video("mkv", "a"), settings), "--remux-video") == "mkv", "MKV");
    Check(After(YtDlpService.BuildDownloadArguments(Video("mp4", "a"), settings), "--merge-output-format") == "mp4", "MP4");
    Check(After(YtDlpService.BuildDownloadArguments(Video("webm", "a"), settings), "-S").Contains("webm"), "WebM");
    Check(!mp3.Any(a => a.Contains("secret") || a.Contains("Cookie")), "cookies must not be on the command line");

    const string percent = "%(downloadmaster_none|%)s"; // a literal % for yt-dlp
    var plain = YtDlpService.BuildDownloadArguments(Video("mkv", "a"), settings, hasFfmpeg: false);
    Check(!plain.Contains("--remux-video") && !plain.Contains("--merge-output-format"), "nothing that needs FFmpeg without FFmpeg");
    Check(After(YtDlpService.BuildDownloadArguments(Video("mkv", "a"), settings), "-o") == After(YtDlpService.BuildDownloadArguments(Video("mkv", "a"), settings), "-o"),
        "the working name is the same next time, so a partial file continues");

    var output = After(YtDlpService.BuildDownloadArguments(Video("mp4", "Vol. 1: 50%(off)s"), settings), "-o");
    Check(output == Path.Combine("root", $"100{percent} mine", FormatHelpers.SanitizeFileName("Vol. 1: 50%(off)s").Replace("%", percent) + "_720p.%(ext)s"), $"name '{output}'");
    settings.NamingTemplate = "{title}";
    Check(Path.GetFileName(After(YtDlpService.BuildDownloadArguments(Video("mp4", "a.b"), settings), "-o")) == "a.b.%(ext)s", "a pattern without {ext} keeps the dots of the title");

    var secret = YtDlpService.HeaderOptions(Video("mp4", "a").RequestHeaders);
    Check(secret == "--add-header 'Cookie:session=secret; it='\"'\"'s'\n--add-header 'User-Agent:UA \"x\"'\n", $"options on stdin: {secret}");
    var foreign = YtDlpService.HeaderOptions(new Dictionary<string, string> { ["Cookie"] = "a=1; name=José; b=2", ["Referer"] = "https://example.com/é", ["X-Name"] = "é" });
    Check(foreign == "--add-header 'Cookie:a=1; b=2'\n--add-header 'Referer:https://example.com/%C3%A9'\n", $"other letters: {foreign}");
    return Task.CompletedTask;
});

await Run("error reports: written, cleaned, limited", () =>
{
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var file = CrashLog.Write("test", "crash", new InvalidOperationException(
        $"GET https://user:pw@files.example.com/a/b.zip?token=secret&x=1 and 'http://x.test/#key' from {home}{Path.DirectorySeparatorChar}Downloads"));
    Check(file is not null && File.Exists(file), "written");
    var text = File.ReadAllText(file!);
    Check(text.StartsWith("test ") && text.Contains("InvalidOperationException") && text.Contains("https://files.example.com/a/b.zip"), text);
    Check(!text.Contains("secret") && !text.Contains("pw@") && !text.Contains("#key") && !text.Contains(home), "no tokens, logins or user name: " + text);
    for (var i = 0; i < 30; i++)
        CrashLog.Write("test", "error", new Exception("again"));
    Check(CrashLog.Files().Count == 10, $"only the newest are kept ({CrashLog.Files().Count})");
    Check(CrashLog.Write("test", "error", null) is null, "an error that repeats does not fill the disk");
    Directory.Delete(CrashLog.Folder, recursive: true);
    return Task.CompletedTask;
});

await Run("notice about a new app version", async () =>
{
    void Latest(string json) => files.Files["/dm/releases/latest/download/version.json"] = Encoding.UTF8.GetBytes(json);
    Task<AppRelease?> Check21() => new AppUpdateChecker(files.Url("/dm"), build: 21).CheckAsync();

    Check(await Check21() is null, "a release without the file is no update and no error");
    Latest("""{"version":"2.0.0-nightly.22","build":22}""");
    Check(await Check21() is { Version: "2.0.0-nightly.22", Build: 22 }, "newer");
    Check(await new AppUpdateChecker(files.Url("/dm"), build: 22).CheckAsync() is null, "the same version");
    Check(await new AppUpdateChecker(files.Url("/dm"), build: 0).CheckAsync() is null && AppUpdateChecker.CurrentBuild == 0, "a build of one's own is left alone");
    Latest("""{"version":"2.0.0","build":30}""");
    Check(await Check21() is { Version: "2.0.0" }, "a stable release after a nightly");
    foreach (var odd in new[] { "[]", "{}", """{"version":"<b>x</b>","build":99}""", """{"version":"3.0.0","build":"99"}""", """{"version":7,"build":99}""" })
    {
        Latest(odd);
        Check(await Check21() is null, $"ignored: {odd}");
    }

    Latest("not json");
    var failed = false;
    try { await Check21(); } catch (System.Text.Json.JsonException) { failed = true; }
    Check(failed, "unreadable");
    Check(new AppUpdateChecker().DownloadPage == "https://github.com/mothannakhzaleh/DownloadMaster/releases/latest", "download page");
});

await Run("app update: setup program is downloaded, checked, cleaned up", async () =>
{
    const string latest = "/up/releases/latest/download/";
    const string asset = "DownloadMaster-nightly-win-x64-setup.exe";
    var setup = MakeData(400_000, seed: 91);
    var about = """{"version":"2.0.0-nightly.31","build":31}"""u8.ToArray();
    void Publish(string? setupSum = null, string? aboutSum = null, string name = asset)
    {
        files.Files[latest + "version.json"] = about;
        files.Files[latest + asset] = setup;
        files.Files[latest + "SHA256SUMS.txt"] = Encoding.ASCII.GetBytes(
            $"{new string('1', 64)}  DownloadMaster-nightly-win-x64.zip\n{setupSum ?? Sha(setup)}  {name}\n{aboutSum ?? Sha(about)}  version.json\n");
    }

    AppUpdater Updater(int build = 30) => new(new AppUpdateChecker(files.Url("/up"), build));
    int Count() => Directory.Exists(AppUpdater.Folder) ? Directory.GetFiles(AppUpdater.Folder).Length : 0;
    // Windows lists a deleted program until the antivirus lets go of it.
    bool Has(int count) => SpinWait.SpinUntil(() => Count() == count, TimeSpan.FromSeconds(5));
    async Task<string> Refused()
    {
        try { await Updater().DownloadAsync(); }
        catch (InvalidDataException ex) { return ex.Message; }
        return "accepted";
    }

    Check(!AppUpdater.IsSupported, "a build of one's own does not replace itself");
    Publish();
    Check(await Updater(31).DownloadAsync() is null && await Updater(40).DownloadAsync() is null && Has(0), "never the same or an older version");
    Publish(setupSum: new string('a', 64));
    Check((await Refused()).Contains("checksum") && Has(0), "a wrong checksum is refused, nothing stays");
    Publish(aboutSum: new string('b', 64));
    Check((await Refused()).Contains("being published") && Has(0), "files of two different builds are not mixed");
    Publish(name: "../evil-win-x64-setup.exe");
    var odd = await Refused();
    Check(odd.Contains("no setup program") && Has(0), $"an odd file name is refused ({odd}, {Count()} files)");

    Publish();
    files.Throttle = (path, _) => path == latest + asset ? 3_000 : 0; // for each of the 16 connections
    using (var closed = new CancellationTokenSource(1500))
    {
        var stopped = false;
        try { await Updater().DownloadAsync(null, closed.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped && Has(1), $"stopped half-way ({Count()} files)");
    }

    files.Throttle = (_, _) => 0;
    var before = files.Log.Count;
    var seen = 0.0;
    var ready = await Updater().DownloadAsync(new DirectProgress(p => seen = p));
    Check(ready is { Release.Build: 31 } && seen == 1 && Sha(File.ReadAllBytes(ready.Path)) == Sha(setup) && Has(1), $"downloaded ({seen}, {Count()} files, {ready})");
    Check(files.Log.Skip(before).Where(q => q.Path == latest + asset).All(q => q.RangeStart is > 0), "continues instead of starting over");
    Check(!WebFileMark.IsSet(ready!.Path), "no web mark after the check");
    var requests = files.RequestsFor(latest + asset).Count();
    Check((await Updater().DownloadAsync())?.Path == ready.Path && files.RequestsFor(latest + asset).Count() == requests, "not downloaded again");

    File.AppendAllText(ready.Path, "x");
    var changed = false;
    try { AppUpdater.Install(ready); } catch (InvalidDataException) { changed = true; }
    Check(changed, "a setup program changed after the check is not started");
    AppUpdater.RemoveInstalled(30);
    Check(Has(1), "one that is still to be installed stays");
    AppUpdater.RemoveInstalled(31);
    Check(Has(0), "removed once installed");

    // The small file, only when the tools here are good enough for the new version.
    const string smallAsset = "DownloadMaster-nightly-win-x64-update.exe";
    var smallSetup = MakeData(50_000, seed: 92);
    async Task<string> Chosen(int needed, int installed, bool offered = true)
    {
        about = Encoding.ASCII.GetBytes($$"""{"version":"2.0.0-nightly.31","build":31,"tools":{{needed}}}""");
        Publish();
        files.Files[latest + smallAsset] = smallSetup;
        if (offered)
            files.Files[latest + "SHA256SUMS.txt"] = [.. files.Files[latest + "SHA256SUMS.txt"], .. Encoding.ASCII.GetBytes($"{Sha(smallSetup)}  {smallAsset}\n")];
        var got = (await new AppUpdater(new AppUpdateChecker(files.Url("/up"), 30), installed).DownloadAsync())!;
        var hash = Sha(File.ReadAllBytes(got.Path));
        return hash == Sha(smallSetup) ? "small" : hash == Sha(setup) ? "full" : "wrong";
    }

    Check(await Chosen(2, 2) == "small" && await Chosen(2, 3) == "small", "same tools: the small file");
    Check(await Chosen(2, 1) == "full" && await Chosen(2, 0) == "full" && await Chosen(0, 1) == "full", "older, missing or unknown tools: the full setup");
    Check(await Chosen(2, 2, offered: false) == "full", "a release without the small file");
    AppUpdater.RemoveInstalled(31);
    Check(Has(0), "both kinds are removed");
});

await Run("Deno for YouTube: downloaded, checked, old one replaced", async () =>
{
    foreach (var link in new[] { "https://www.youtube.com/watch?v=x", "https://youtu.be/x", "https://music.youtube.com/watch?v=x", "https://www.youtube-nocookie.com/embed/x" })
        Check(DenoInstaller.IsYouTube(link), link);
    foreach (var link in new[] { "https://youtube.com.evil.test/x", "https://vimeo.com/1", "https://notyoutube.com/x", "youtube", null })
        Check(!DenoInstaller.IsYouTube(link), $"not YouTube: {link}");

    if (DenoInstaller.AssetName is not { } asset)
        return;
    byte[] Zip(string name)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry(name).Open())
            entry.Write(MakeData(200_000, seed: 93));
        return stream.ToArray();
    }

    var good = Zip("deno" + ToolLocator.ExeSuffix);
    void Publish(string v, byte[] content, string? checksum = null)
    {
        files.Redirects["/deno/releases/latest"] = $"/deno/releases/tag/v{v}";
        files.Files[$"/deno/releases/tag/v{v}"] = "page"u8.ToArray();
        files.Files[$"/deno/releases/download/v{v}/{asset}"] = content;
        files.Files[$"/deno/releases/download/v{v}/{asset}.sha256sum"] = Encoding.ASCII.GetBytes($"\r\nAlgorithm : SHA256\r\nHash      : {(checksum ?? Sha(content)).ToUpperInvariant()}\r\n");
    }

    string? reports = "2.9.10";
    var deno = new DenoInstaller(files.Url("/deno"), (_, _) => Task.FromResult(reports));
    bool Only(params string[] versions) => SpinWait.SpinUntil(() => (Directory.Exists(ToolLocator.UpdatedToolsDir) ? Directory.GetFiles(ToolLocator.UpdatedToolsDir, "deno*") : [])
        .Order().SequenceEqual(versions.Select(ToolLocator.UpdatedDenoPath).Order()), TimeSpan.FromSeconds(5));
    async Task<string> Refused()
    {
        try { await deno.InstallAsync(); }
        catch (InvalidDataException ex) { return ex.Message; }
        return "accepted";
    }

    Publish("2.9.10", good, checksum: new string('a', 64));
    Check((await Refused()).Contains("checksum") && Only(), "a wrong checksum is refused, nothing stays");
    Publish("2.9.10", Zip("../deno.exe"));
    Check((await Refused()).Contains("no program") && Only(), "an archive with something else is refused");
    Publish("2.9.10", good);
    reports = null;
    Check((await Refused()).Contains("does not work") && Only(), "a program that does not start is refused");
    reports = "2.9.10";
    Publish("..%2Fevil", good);
    Check((await Refused()).Contains("newest") && Only(), "an odd version name is refused");

    Publish("2.9.10", good);
    var seen = 0.0;
    void Note(double part) => seen = part;
    DenoInstaller.Downloading += Note;
    await deno.InstallAsync();
    DenoInstaller.Downloading -= Note;
    Check(Only("2.9.10") && seen == 1 && ToolLocator.OwnDeno == ToolLocator.UpdatedDenoPath("2.9.10"), $"installed ({seen}, {ToolLocator.OwnDeno})");
    var requests = files.RequestsFor($"/deno/releases/download/v2.9.10/{asset}").Count();
    await deno.InstallAsync();
    await deno.RefreshAsync();
    Check(files.RequestsFor($"/deno/releases/download/v2.9.10/{asset}").Count() == requests, "not downloaded again");

    Publish("2.10.0", good);
    reports = "2.10.0";
    await deno.RefreshAsync();
    Check(Only("2.9.10"), "a fresh one is left alone");
    File.SetLastWriteTimeUtc(ToolLocator.UpdatedDenoPath("2.9.10"), DateTime.UtcNow.AddDays(-61));
    await deno.RefreshAsync();
    Check(Only("2.10.0"), "an old one is replaced");
    File.Delete(ToolLocator.UpdatedDenoPath("2.10.0"));
    ToolLocator.ConfigureBundled();
});

await Run("yt-dlp update: newest, checksum, broken program, old versions", async () =>
{
    const string version = "2026.12.12";
    var asset = YtDlpUpdater.AssetName!;
    var program = MakeData(300_000, seed: 77);
    void Publish(string v, byte[] content, string? checksum = null)
    {
        files.Redirects["/yt/releases/latest"] = $"/yt/releases/tag/{v}";
        files.Files[$"/yt/releases/tag/{v}"] = "page"u8.ToArray();
        files.Files[$"/yt/releases/download/{v}/{asset}"] = content;
        files.Files[$"/yt/releases/download/{v}/SHA2-256SUMS"] = Encoding.ASCII.GetBytes($"{new string('0', 64)}  {asset}.zip\n{checksum ?? Sha(content)}  {asset}\n");
    }

    // Stands in for starting the program: the made-up one cannot run.
    string? reports = version;
    var started = new List<string>();
    var updater = new YtDlpUpdater(files.Url("/yt"), (path, _) =>
    {
        started.Add(path);
        return Task.FromResult(path.Contains("download-") ? reports : null);
    });
    async Task<string> Refused()
    {
        try { await updater.UpdateAsync(); }
        catch (InvalidDataException ex) { return ex.Message; }
        return "accepted";
    }

    int Installed() => ToolLocator.UpdatedYtDlps().Count;
    int Files() => Directory.Exists(ToolLocator.UpdatedToolsDir) ? Directory.GetFiles(ToolLocator.UpdatedToolsDir).Count(f => !f.EndsWith("update.lock")) : 0;
    // Windows lists a deleted program until the antivirus lets go of it.
    bool Has(int count) => SpinWait.SpinUntil(() => Files() == count, TimeSpan.FromSeconds(5));

    Publish(version, program, checksum: new string('a', 64));
    Check((await Refused()).Contains("checksum") && Has(0), "a wrong checksum is refused, nothing stays");
    Check(started.All(p => !p.Contains("download-")), "a program with a wrong checksum must never be started");
    Publish(version, program);
    reports = null;
    Check((await Refused()).Contains("does not work") && Has(0), "a program that does not start is refused");
    files.Redirects["/yt/releases/latest"] = "/yt/releases/tag/..%2Fevil";
    files.Files["/yt/releases/tag/..%2Fevil"] = "page"u8.ToArray();
    Check((await Refused()).Contains("newest") && Has(0), "an odd version name is refused");

    Publish(version, program);
    using (new FileStream(Path.Combine(ToolLocator.UpdatedToolsDir, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        var busy = false;
        try { await updater.UpdateAsync(); }
        catch (IOException ex) { busy = ex.Message.Contains("Another"); }
        Check(busy, "one update at a time, also between programs");
    }

    // Interrupted (the app was closed): the next attempt continues.
    Publish(version, program);
    reports = version;
    var programPath = $"/yt/releases/download/{version}/{asset}";
    files.Throttle = (path, _) => path == programPath ? 20_000 : 0;
    using (var closed = new CancellationTokenSource(1500))
    {
        var stopped = false;
        try { await updater.UpdateAsync(null, closed.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped && Installed() == 0 && Has(1), $"stopped half-way ({Files()} files)");
    }

    files.Throttle = (_, _) => 0;
    var before = files.Log.Count;
    var seen = 0.0;
    var result = await updater.UpdateAsync(new DirectProgress(p => seen = p));
    Check(result is { Updated: true, Version: version } && seen == 1, $"updated ({result}, {seen})");
    Check(files.Log.Skip(before).Where(q => q.Path == programPath).All(q => q.RangeStart is > 0), "continues instead of starting over");
    Check(Has(1) && !WebFileMark.IsSet(ToolLocator.UpdatedYtDlpPath(version)), "nothing but the program is left, without a web mark");
    Check(ToolLocator.YtDlpExecutable == ToolLocator.UpdatedYtDlpPath(version) && ToolLocator.YtDlpVersion == version, $"in use: {ToolLocator.YtDlpExecutable}");
    Check(Sha(File.ReadAllBytes(ToolLocator.YtDlpExecutable!)) == Sha(program), "content");
    if (!OperatingSystem.IsWindows())
        Check((File.GetUnixFileMode(ToolLocator.YtDlpExecutable!) & UnixFileMode.UserExecute) != 0, "may be started");

    var requests = files.RequestsFor($"/yt/releases/download/{version}/{asset}").Count();
    Check(await updater.UpdateAsync() is { Updated: false, Version: version }, "nothing newer");
    Check(files.RequestsFor($"/yt/releases/download/{version}/{asset}").Count() == requests, "not downloaded again");

    foreach (var next in new[] { "2027.01.05", "2027.01.05.1" })
    {
        Publish(next, program);
        reports = next;
        Check((await updater.UpdateAsync()).Updated && ToolLocator.YtDlpVersion == next, $"then {next}");
    }

    Check(Installed() == 2, $"the newest and the one before are kept ({Installed()})");
    File.WriteAllText(Path.Combine(ToolLocator.UpdatedToolsDir, "yt-dlp-9999.99.99.99x" + ToolLocator.ExeSuffix), "x");
    ToolLocator.ConfigureBundled();
    Check(ToolLocator.YtDlpVersion == "2027.01.05.1", "other names are ignored");
    Check(YtDlpUpdater.CompareVersions("2026.12.12", "2026.12.12.1") < 0 && YtDlpUpdater.CompareVersions("2026.02.01", "2026.01.31") > 0
        && YtDlpUpdater.CompareVersions("2020.01.01", null) > 0, "version order");

    // A runtime is only named to a yt-dlp that is new enough to know the option.
    var url = new DownloadItem { Url = "https://example.com/v", Title = "a" };
    Check(YtDlpService.BuildDownloadArguments(url, new AppSettings()).Contains("--js-runtimes") == (ToolLocator.JsRuntime is not null), "JavaScript runtime");
    Directory.Delete(ToolLocator.UpdatedToolsDir, recursive: true);
    ToolLocator.ConfigureBundled();
    Check(ToolLocator.YtDlpVersion is null && ToolLocator.JsRuntime is null, "an unknown version gets no new options");

    var elsewhere = Path.Combine(runDir, "homebrew");
    Directory.CreateDirectory(elsewhere);
    File.WriteAllText(Path.Combine(elsewhere, "yt-dlp" + ToolLocator.ExeSuffix), "x");
    var path = Environment.GetEnvironmentVariable("PATH");
    try
    {
        Environment.SetEnvironmentVariable("PATH", elsewhere + Path.PathSeparator + path);
        ToolLocator.ConfigureBundled();
        var foreign = false;
        try { await updater.UpdateAsync(); }
        catch (NotSupportedException) { foreign = true; }
        Check(foreign && Has(0), "a yt-dlp from a package manager is left to it");
    }
    finally
    {
        Environment.SetEnvironmentVariable("PATH", path);
        ToolLocator.ConfigureBundled();
    }

    // Not ours to replace (no version note): the daily check leaves it alone.
    using var stop = new CancellationTokenSource(200);
    await updater.RunDailyAsync(() => true, null, stop.Token);
});

await Run("the chosen quality and file type are kept", () =>
{
    static VideoInfo Video(params int[] heights)
    {
        var info = new VideoInfo();
        var formats = heights.Select(h => $$"""{"ext":"mp4","vcodec":"avc1","height":{{h}}}""").Append("""{"ext":"webm","vcodec":"none"}""");
        using var json = System.Text.Json.JsonDocument.Parse($$"""{"formats":[{{string.Join(",", formats)}}]}""");
        VideoFormatAnalyzer.PopulateFromJson(info, json.RootElement, "mp4");
        return info;
    }

    var hd = Video(360, 720, 1080);
    Check(VideoFormatAnalyzer.Resolve(hd, "360p", "mp3") == ("360p", "mp3"), "a lower quality and MP3");
    Check(VideoFormatAnalyzer.Resolve(hd, "best", "mkv") == ("best", "mkv"), "best and MKV");
    Check(VideoFormatAnalyzer.Resolve(hd, "2160p", "webm") == ("1080p", "webm"), "no more than the video has");
    Check(hd.AvailableFormats.Contains("mkv") && hd.AvailableFormats.Contains("mp3"), "MKV and MP3 are always offered");
    Check(VideoFormatAnalyzer.Resolve(new VideoInfo { IsPlaylist = true }, "480p", "mp3") == ("480p", "mp3"), "playlists too");
    var photo = new VideoInfo { MaxHeight = 0, RecommendedQuality = "best", RecommendedFormat = "jpg", AvailableFormats = ["jpg"] };
    Check(VideoFormatAnalyzer.Resolve(photo, "1080p", "mp4") == ("best", "jpg"), "photos");
    return Task.CompletedTask;
});

await Run("yt-dlp for real: MP3 and MKV, odd titles, cookies through stdin", async () =>
{
    // Uses the tools of a developer's checkout; CI has none.
    var tools = Path.Combine(repoRoot, "src", "DownloadMaster", "tools");
    var oldPath = Environment.GetEnvironmentVariable("PATH");
    Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, tools, Path.Combine(tools, "ffmpeg"), oldPath));
    try
    {
        ToolLocator.ConfigureBundled();
        if (!ToolLocator.HasYtDlp || !ToolLocator.HasFfmpeg)
        {
            Console.WriteLine("       (skipped: yt-dlp or FFmpeg not found)");
            return;
        }

        var sample = Path.Combine(runDir, "sample.mp4");
        var made = await ExternalToolRunnerForTests(ToolLocator.FfmpegExePath!, "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc=d=1:s=64x64",
            "-f", "lavfi", "-i", "sine=d=1", "-shortest", sample);
        Check(made == 0, "FFmpeg made the sample");
        files.Files["/clip.mp4"] = await File.ReadAllBytesAsync(sample);
        const string cookie = "session=it's%20$HOME; theme=dark";
        files.RequiredCookie["/clip.mp4"] = cookie;

        const string title = "50%(off)s 100% $PATH %PATH% it's";
        var folder = Path.Combine(saveDir, "100% real");
        Directory.CreateDirectory(folder);
        var earlier = Path.Combine(folder, $"{title}_best.mp4");
        await File.WriteAllTextAsync(earlier, "downloaded before");
        await Task.WhenAll(new[] { "mp3", "mkv" }.Select(async format =>
        {
            var item = new DownloadItem
            {
                Url = files.Url("/clip.mp4"), Title = title, Format = format, Quality = "best", NoPlaylist = true, SaveFolder = folder,
                RequestHeaders = new Dictionary<string, string> { ["Cookie"] = cookie }
            };
            await new YtDlpService().DownloadAsync(item, new AppSettings(), null);
            Check(Path.GetFileName(item.OutputPath) == (format == "mp3" ? $"{title}.mp3" : $"{title}_best.{format}"), $"{format}: saved as '{item.OutputPath}'");
            Check(Path.GetFileName(Path.GetDirectoryName(item.OutputPath)) == "100% real", "folder name");
            var head = new byte[4];
            using (var file = File.OpenRead(item.OutputPath))
                file.ReadExactly(head);
            Check(format == "mkv" ? head[0] == 0x1A && head[1] == 0x45 : head.AsSpan(0, 3).SequenceEqual("ID3"u8) || head[0] == 0xFF, $"{format} content");
            if (OperatingSystem.IsWindows())
                Check(WebFileMark.IsSet(item.OutputPath), "marked as coming from the internet");
        }));

        Check(await File.ReadAllTextAsync(earlier) == "downloaded before", "an MP4 downloaded earlier must survive the conversions");
        Check(Directory.GetFiles(folder).Length == 3, $"no leftovers: {string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName))}");

        // Without the cookie: the message is the site's error, not yt-dlp's remarks about its options.
        var refused = string.Empty;
        try
        {
            await new YtDlpService().FetchInfoAsync(files.Url("/clip.mp4"), requestHeaders: new Dictionary<string, string> { ["Cookie"] = "other=1" });
        }
        catch (InvalidOperationException ex) { refused = ex.Message; }
        Check(refused.StartsWith("ERROR") && refused.Contains("403"), $"error text '{refused}'");
    }
    finally
    {
        Environment.SetEnvironmentVariable("PATH", oldPath);
        ToolLocator.ConfigureBundled();
    }
});

await Run("login files are private", () =>
{
    var source = Path.Combine(runDir, "login.txt");
    AtomicFile.WriteAllText(source, "# Netscape HTTP Cookie File\n.instagram.com\tTRUE\t/\tTRUE\t0\tsessionid\tx\n");
    var (file, folder) = InstagramCookieSession.CopyForDownload(source);
    Check(File.Exists(file), "copied");
    if (!OperatingSystem.IsWindows())
    {
        const UnixFileMode others = (UnixFileMode)0b000_111_111;
        Check((File.GetUnixFileMode(source) & others) == 0, "the saved file is for this user only");
        Check((File.GetUnixFileMode(folder) & others) == 0, "the temporary folder is for this user only");
        File.SetUnixFileMode(source, (UnixFileMode)0b110_100_100);
        AtomicFile.MakePrivate(source);
        Check((File.GetUnixFileMode(source) & others) == 0, "an older file is made private");
    }

    Directory.Delete(folder, recursive: true);
    return Task.CompletedTask;
});

await Run("bridge /api/v1/instagram/collect route", async () =>
{
    using var bridge = new LocalBridgeServer(() => new BridgeStatus());
    bridge.InstagramCollectReceived = InstagramCollectRelay.Deliver;
    if (!bridge.TryStart(out var error))
    {
        Console.WriteLine($"       (skipped: {error})");
        return;
    }

    using var http = new HttpClient();
    async Task<int> Post(string body, string? origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{LocalBridgeServer.Port}/api/v1/instagram/collect")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        using var response = await http.SendAsync(request);
        return (int)response.StatusCode;
    }

    string Batch(string nonce) =>
        $$"""{"nonce":"{{nonce}}","phase":"posts","items":[{"section":"posts","code":"AbC_1","pk":"1001","takenAt":1700000000,"username":"sample","thumbnail":"https://a.cdninstagram.com/t.webp","media":[{"type":"image","url":"https://a.cdninstagram.com/p.webp","width":1080,"height":1350}]}],"highlights":[{"id":"555","title":"Trips"}]}""";

    Check(await Post(Batch("abc"), null) == 403, "a plain local process may not send Instagram data");
    Check(await Post(Batch("abc"), "https://evil.example") == 403, "a web page may not send Instagram data");
    Check(await Post(Batch("abc"), "chrome-extension://abc") == 409, "refused while no Fetch waits");
    Check(await Post("{\"phase\":\"posts\"}", "chrome-extension://abc") == 400, "a batch without a nonce is invalid");

    using (var collect = InstagramCollectRelay.Begin())
    {
        Check(await Post(Batch("wrong"), "chrome-extension://abc") == 409, "another nonce is refused");
        Check(await Post(Batch(collect.Nonce), "chrome-extension://abc") == 202, "the waiting Fetch's nonce is accepted");
        Check(collect.Batches.TryRead(out var got) && got.Items is [{ Code: "AbC_1", Media: [{ Width: 1080 }] }] && got.Highlights is [{ Id: "555" }],
            "batch parsed");

        using var newer = InstagramCollectRelay.Begin();
        Check(await Post(Batch(collect.Nonce), "chrome-extension://abc") == 409, "a replaced Fetch's nonce is refused");
    }
});

await Run("Instagram extension collect builds sections, CDN files only", () =>
{
    static BridgeInstagramMedia Img(string url) => new() { Type = "image", Url = url, Width = 1080, Height = 1350 };
    static BridgeInstagramMedia Vid(string url) => new() { Type = "video", Url = url, Width = 720, Height = 1280 };
    const string Cdn = "https://scontent.cdninstagram.com/v/";

    var collect = new InstagramExtensionCollect("Sample");
    collect.Add(new BridgeInstagramCollectRequest
    {
        Nonce = "n",
        Highlights = [new() { Id = "555", Title = "Trips" }, new() { Id = "not-a-number" }],
        Items =
        [
            new() { Section = "posts", Code = "Photo1", Pk = "1", TakenAt = 1700000000, Username = "sample", Media = [Img(Cdn + "1.webp")] },
            new() { Section = "posts", Code = "Reel2", Pk = "2", TakenAt = 1700000500, Username = "sample", Media = [Vid(Cdn + "2.mp4")] },
            new() { Section = "posts", Code = "Car3", Pk = "3", TakenAt = 1700000900, Username = "sample", Media = [Img(Cdn + "3a.webp"), Vid("https://video.xx.fbcdn.net/3b.mp4")] },
            new() { Section = "posts", Code = "Other", Pk = "4", Username = "someone.else", Media = [Img(Cdn + "4.webp")] },
            new() { Section = "posts", Code = "Evil", Pk = "5", Username = "sample", Media = [Img("https://evil.example/5.webp"), Img("http://a.cdninstagram.com/5.webp")] },
            new() { Section = "stories", Pk = "6", TakenAt = 1700001000, Username = "sample", Media = [Vid(Cdn + "6.mp4")] },
            new() { Section = "highlight:555", Pk = "7", Username = "sample", Media = [Img(Cdn + "7.webp")] },
            new() { Section = "highlight:555", Pk = "8", Username = "sample", Media = [Img(Cdn + "8.webp")] },
            new() { Section = "../../etc", Pk = "9", Media = [Img(Cdn + "9.webp")] }
        ]
    });
    // The same carousel again, now complete: replaces the first copy instead of adding one.
    var added = collect.Add(new BridgeInstagramCollectRequest
    {
        Nonce = "n",
        Done = true,
        Items = [new() { Section = "posts", Code = "Car3", Pk = "3", TakenAt = 1700000900, Username = "sample", Media = [Img(Cdn + "3a.webp"), Vid("https://video.xx.fbcdn.net/3b.mp4"), Img(Cdn + "3c.webp")] }]
    });

    Check(added == 0 && collect.Done, "repeat item merged, done seen");
    Check(collect.ItemCount == 6, $"other accounts, non-CDN files and bad sections dropped ({collect.ItemCount})");

    var sections = collect.BuildSections(key => key switch
    {
        "InstagramHighlightSection" => "Highlight: {0}",
        "InstagramStoryItem" => "Story · {0}",
        "InstagramPostItem" => "{0} · {1}",
        "InstagramCarouselBatch" => "{0} · All ({1})",
        "InstagramCarouselSlideItem" => "{0} · {1}/{2} · {3}",
        "InstagramHighlightStoryItem" => "{0}/{1} · {2}",
        _ => key
    });
    Check(string.Join(",", sections.Select(s => s.Key)) == "stories,highlight-555,posts", "section order");

    var posts = sections.Single(s => s.Key == "posts").Items;
    Check(string.Join(",", posts.Select(i => i.Kind)) == "carousel,carousel-slide,carousel-slide,carousel-slide,reel,post", "newest first, carousel grouped");
    Check(posts[0].DirectMedia is { Count: 3 } && posts[0].Url == "https://www.instagram.com/p/Car3/", "carousel lists every file");
    Check(posts[1].DirectMedia is [{ FileName: "sample_Car3_1.webp", IsVideo: false }] && posts[2].DirectMedia is [{ FileName: "sample_Car3_2.mp4", IsVideo: true }],
        "slide files named per slide");
    Check(posts.Take(4).All(i => i.Url == "https://www.instagram.com/p/Car3/"), "slides share the post URL");
    Check(posts[5].DirectMedia is [{ FileName: "sample_Photo1.webp" }], "single photo name");

    var highlight = sections.Single(s => s.Key == "highlight-555");
    Check(highlight.Title == "Highlight: Trips" && highlight.BatchUrl is null, "highlight title, no yt-dlp batch URL");
    Check(highlight.Items is [{ Kind: "highlight", HighlightStoryIndex: null, DirectMedia.Count: 2 }, { Kind: "highlight-story", HighlightStoryIndex: 1 }, { Kind: "highlight-story", HighlightStoryIndex: 2 }],
        "highlight batch + stories");
    Check(highlight.Items[1].DirectMedia is [{ FileName: "Sample_Trips_7.webp" }], $"highlight file name ({highlight.Items[1].DirectMedia?[0].FileName})");

    var stories = sections.Single(s => s.Key == "stories").Items;
    Check(stories is [{ Kind: "story", DirectMedia: [{ FileName: "Sample_story_6.mp4", IsVideo: true }] }], "story");

    var single = new InstagramExtensionCollect(null, "Photo1");
    single.Add(new BridgeInstagramCollectRequest
    {
        Nonce = "n",
        Items =
        [
            new() { Section = "posts", Code = "Photo1", Pk = "1", Username = "sample", Media = [Img(Cdn + "1.webp")] },
            new() { Section = "posts", Code = "Suggested", Pk = "10", Username = "other", Media = [Img(Cdn + "10.webp")] }
        ]
    });
    Check(single.ItemCount == 1, "a single post keeps only that post");

    // Links to one story or highlight are read the same way, and keep only that.
    static string Target(string url) => InstagramTarget.Parse(url) is { } t ? $"{t.Username}|{t.Code}|{t.Section}|{t.StoryPk}|{t.PageUrl[25..]}" : "-";
    Check(Target("https://www.instagram.com/sample/") == "sample||||/sample/", "profile");
    Check(Target("https://instagram.com/p/Ab_1-x/?img_index=2") == "|Ab_1-x|||/p/Ab_1-x/" && Target("https://www.instagram.com/sample/reel/Ab1/") == "|Ab1|||/p/Ab1/", "posts, old and new form");
    Check(Target("https://www.instagram.com/stories/sample/123/") == "sample||stories|123|/stories/sample/123/" && Target("https://www.instagram.com/stories/sample/") == "sample||stories||/stories/sample/", "stories");
    Check(Target("https://www.instagram.com/stories/highlights/555/") == "||highlight:555||/stories/highlights/555/", "highlight");
    foreach (var none in new[] { "https://www.instagram.com/explore/", "https://instagram.com.evil.test/sample/", "https://www.instagram.com/", "https://www.instagram.com/a%22b/", "ftp://instagram.com/x", "https://www.instagram.com/../" })
        Check(Target(none) == "-", $"not a target: {none}");

    BridgeInstagramCollectRequest Loaded() => new()
    {
        Nonce = "n",
        Items =
        [
            new() { Section = "stories", Pk = "123", Username = "sample", Media = [Img(Cdn + "s1.webp")] },
            new() { Section = "stories", Pk = "124", Username = "sample", Media = [Img(Cdn + "s2.webp")] },
            new() { Section = "stories", Pk = "125", Username = "other", Media = [Img(Cdn + "s3.webp")] },
            new() { Section = "highlight:555", Pk = "126", Username = "sample", Media = [Img(Cdn + "h1.webp")] },
            new() { Section = "highlight:556", Pk = "127", Username = "sample", Media = [Img(Cdn + "h2.webp")] }
        ]
    };
    foreach (var (link, count) in new[] { ("stories/sample/123/", 1), ("stories/sample/", 2), ("stories/highlights/555/", 1) })
    {
        var one = new InstagramExtensionCollect(InstagramTarget.Parse("https://www.instagram.com/" + link)!);
        one.Add(Loaded());
        Check(one.ItemCount == count, $"{link} keeps {count} ({one.ItemCount})");
    }

    Check(InstagramExtensionCollect.SafeFileName("a<b>:c/d\\e|f?g*h\"i") == "a_b__c_d_e_f_g_h_i", "file name sanitized");
    Check(!InstagramExtensionCollect.IsAllowedMediaUrl("https://cdninstagram.com.evil.example/x")
        && !InstagramExtensionCollect.IsAllowedMediaUrl("https://user@a.cdninstagram.com/x")
        && !InstagramExtensionCollect.IsAllowedMediaUrl("https://a.cdninstagram.com:8443/x")
        && InstagramExtensionCollect.IsAllowedMediaUrl("https://video-xx1-1.xx.fbcdn.net/o1/v.mp4"), "CDN host check");
    return Task.CompletedTask;
});

// ---- queues ---------------------------------------------------------------------------------

await Run("a cancelled waiting download never starts, a retry does", async () =>
{
    var (m, s) = NewManager();
    s.Current.MaxConcurrentDownloads = 1;
    m.ApplyQueueSettings();
    foreach (var name in new[] { "slow", "waiting" })
        files.Files[$"/q1/{name}.bin"] = MakeData(600 * 1024, 21);
    files.Throttle = (path, _) => path == "/q1/slow.bin" ? 300 * 1024 : 0;
    var slow = FileItem("/q1/slow.bin");
    var waiting = FileItem("/q1/waiting.bin");
    await m.EnqueueAsync(slow);
    await m.EnqueueAsync(waiting);
    await m.EnqueueAsync(waiting); // twice is the same as once
    await Until(() => slow.Status == DownloadStatus.Downloading);
    m.Cancel(waiting);
    await Until(() => slow.Status == DownloadStatus.Completed, 15);
    await Task.Delay(400);
    Check(waiting.Status == DownloadStatus.Cancelled, $"stays cancelled ({waiting.Status})");
    Check(!files.RequestsFor("/q1/waiting.bin").Any(), "no request was made for it");
    await m.EnqueueAsync(waiting);
    await Until(() => waiting.Status == DownloadStatus.Completed);
    files.Throttle = (_, _) => 0;
});

await Run("cancel and retry at once continues in the same file", async () =>
{
    var (m, _) = NewManager();
    var data = MakeData(3 * 1024 * 1024, 22);
    files.Files["/q2/a.bin"] = data;
    files.Throttle = (path, _) => path == "/q2/a.bin" ? 400 * 1024 : 0;
    var item = FileItem("/q2/a.bin");
    await m.EnqueueAsync(item);
    await Until(() => item.Progress > 5);
    m.Cancel(item);
    files.Throttle = (_, _) => 0;
    await m.EnqueueAsync(item);
    await Until(() => QueueStore.IsFinished(item.Status) && item.Status != DownloadStatus.Cancelled);
    Check(item.Status == DownloadStatus.Completed, $"{item.Status} {item.ErrorMessage}");
    Check(Sha(File.ReadAllBytes(item.OutputPath)) == Sha(data), "content matches");
});

await Run("named queues have their own slots; raising a limit applies at once", async () =>
{
    var (m, s) = NewManager();
    s.Current.MaxConcurrentDownloads = 1;
    s.Current.Queues = [new DownloadQueue { Name = "Media", MaxConcurrent = 1 }];
    m.ApplyQueueSettings();
    files.Throttle = (path, _) => path.StartsWith("/q3/") ? 200 * 1024 : 0;
    var items = new List<DownloadItem>();
    foreach (var (name, queue) in new[] { ("m1", ""), ("m2", ""), ("v1", "media"), ("v2", "Media"), ("gone", "Deleted") })
    {
        files.Files[$"/q3/{name}.bin"] = MakeData(900 * 1024, 23);
        var item = FileItem($"/q3/{name}.bin");
        item.QueueName = queue;
        items.Add(item);
        await m.EnqueueAsync(item);
    }

    await Until(() => items[0].Status == DownloadStatus.Downloading && items[2].Status == DownloadStatus.Downloading);
    Check(items[1].Status == DownloadStatus.Queued && items[3].Status == DownloadStatus.Queued, "one per queue");
    Check(items[4].Status == DownloadStatus.Queued, "a deleted queue means Main");
    s.Current.Queues[0].MaxConcurrent = 2;
    m.ApplyQueueSettings();
    await Until(() => items[3].Status == DownloadStatus.Downloading, 2);
    Check(items[1].Status == DownloadStatus.Queued, "Main is unchanged");
    Check(m.Withdraw(items[1]) && !m.Withdraw(items[0]), "only waiting items can be withdrawn");
    await Task.Delay(200);
    Check(items[1].Status == DownloadStatus.Queued, "withdrawn is not cancelled");
    // Renamed with one running: it still counts, so the limit holds under the new name.
    s.Current.Queues = [new DownloadQueue { Name = "Late", RenamedFrom = "Media", MaxConcurrent = 2 }];
    m.ApplyQueueSettings();
    files.Files["/q3/v3.bin"] = MakeData(900 * 1024, 23);
    var third = FileItem("/q3/v3.bin");
    third.QueueName = "Late";
    await m.EnqueueAsync(third);
    await Task.Delay(300);
    Check(third.Status == DownloadStatus.Queued, $"both slots are still taken after a rename ({third.Status})");
    m.Cancel(items[2]);
    await Until(() => third.Status == DownloadStatus.Downloading, 3);
    foreach (var item in items.Append(third))
        m.Cancel(item);
    files.Throttle = (_, _) => 0;
});

await Run("moving a waiting download keeps its login file", async () =>
{
    var (m, s) = NewManager();
    s.Current.MaxConcurrentDownloads = 1;
    m.ApplyQueueSettings();
    files.Files["/q5/a.bin"] = MakeData(900 * 1024, 25);
    files.Throttle = (path, _) => path == "/q5/a.bin" ? 200 * 1024 : 0;
    var running = FileItem("/q5/a.bin");
    var folder = Directory.CreateDirectory(Path.Combine(runDir, "ig-login")).FullName;
    var waiting = new DownloadItem { Url = "https://www.instagram.com/p/x/", Kind = DownloadKind.Instagram, InstagramCookieTempDir = folder, SaveFolder = runDir };
    await m.EnqueueAsync(running);
    await m.EnqueueAsync(waiting);
    Check(m.Withdraw(waiting), "withdrawn");
    await Task.Delay(200);
    Check(Directory.Exists(folder) && waiting.Status == DownloadStatus.Queued, "login file kept for the next attempt");
    await m.EnqueueAsync(waiting);
    m.Cancel(waiting);
    await Until(() => !Directory.Exists(folder), 3);
    m.Cancel(running);
    files.Throttle = (_, _) => 0;
});

await Run("per-download and per-queue speed limits", async () =>
{
    var (m, s) = NewManager();
    s.Current.Queues = [new DownloadQueue { Name = "Slow", MaxConcurrent = 2, SpeedLimitKbps = 1024 }];
    m.ApplyQueueSettings();
    async Task<double> Time(params DownloadItem[] items)
    {
        var clock = Stopwatch.StartNew();
        foreach (var item in items)
            await m.EnqueueAsync(item);
        await Until(() => items.All(i => i.Status == DownloadStatus.Completed), 20);
        return clock.Elapsed.TotalSeconds;
    }

    foreach (var name in new[] { "own", "s1", "s2", "free" })
        files.Files[$"/q4/{name}.bin"] = MakeData(2 * 1024 * 1024, 24);
    var own = FileItem("/q4/own.bin");
    own.SpeedLimitKbps = 1024;
    var ownTime = await Time(own);
    Check(ownTime is > 1.4 and < 4, $"2 MB at 1 MB/s took {ownTime:0.0} s");
    var shared = new[] { FileItem("/q4/s1.bin"), FileItem("/q4/s2.bin") };
    foreach (var item in shared)
        item.QueueName = "Slow";
    var sharedTime = await Time(shared);
    Check(sharedTime is > 3.2 and < 7, $"two 2 MB files sharing 1 MB/s took {sharedTime:0.0} s");
    var freeTime = await Time(FileItem("/q4/free.bin"));
    Check(freeTime < 1.4, $"Main is not limited ({freeTime:0.0} s)");
});

await Run("queue windows: hold, move, delete", async () =>
{
    var now = new DateTime(2026, 1, 1, 12, 0, 0);
    var started = new List<DownloadItem>();
    var list = new List<DownloadItem>();
    var set = new QueueSet(i => { started.Add(i); return Task.CompletedTask; }, _ => { }, _ => { }, _ => false, () => list, () => now);
    var s = new AppSettings
    {
        MediaQueue = "Night",
        Queues = [new DownloadQueue { Name = "Night", StartEnabled = true, StartTime = "22:00", StopEnabled = true, StopTime = "06:00" }]
    };
    await set.ConfigureAsync(s);
    DownloadItem New(DownloadKind kind)
    {
        var item = new DownloadItem { Url = "https://e.test/x", Kind = kind };
        list.Add(item);
        return item;
    }

    var video = New(DownloadKind.Video);
    var file = New(DownloadKind.DirectFile);
    Check(await set.StartOrHoldAsync(video) && video.QueueName == "Night", "videos go to the media queue and wait");
    Check(!await set.StartOrHoldAsync(file) && file.QueueName == "", "files go to Main and start");
    Check(set.HeldCount == 1 && set.NextStart(video).Hour == 22, "next start");
    await set.MoveAsync(video, "");
    Check(started.Contains(video) && set.HeldCount == 0, "moving to Main starts it");

    var second = New(DownloadKind.Video);
    await set.StartOrHoldAsync(second);
    now = now.AddHours(11);
    set.Tick();
    Check(started.Contains(second), "starts when the window opens");
    now = now.AddHours(12);
    var third = New(DownloadKind.Video);
    await set.StartOrHoldAsync(third);
    s.Queues = [];
    await set.ConfigureAsync(s);
    Check(started.Contains(third) && set.HeldCount == 0, "deleting the queue sends its downloads to Main");
});

await Run("queue windows: rename, delete and move with paused downloads", async () =>
{
    var now = new DateTime(2026, 1, 1, 23, 0, 0);
    var list = new List<DownloadItem>();
    var started = new List<DownloadItem>();
    var set = new QueueSet(i => { started.Add(i); return Task.CompletedTask; },
        i => i.Status = DownloadStatus.Paused, i => i.Status = DownloadStatus.Downloading, _ => false, () => list, () => now);
    static DownloadQueue Night(string name) => new() { Name = name, StartEnabled = true, StartTime = "22:00", StopEnabled = true, StopTime = "06:00" };
    var s = new AppSettings { Queues = [Night("Night"), Night("Other")] };
    await set.ConfigureAsync(s);
    DownloadItem New(string queue, DownloadStatus status)
    {
        var item = new DownloadItem { Url = "https://e.test/x", Kind = DownloadKind.DirectFile, QueueName = queue, Status = status };
        list.Add(item);
        return item;
    }

    var running = New("Night", DownloadStatus.Downloading);
    var moved = New("Other", DownloadStatus.Downloading);
    set.Tick();
    now = now.AddHours(9); // 08:00: closed
    set.Tick();
    Check(running is { Status: DownloadStatus.Paused, PausedBySchedule: true } && moved.PausedBySchedule, "the window closes");
    Check(QueueStore.ToItem(QueueStore.ToSaved(running), "").Status == DownloadStatus.Queued, "restored as waiting, not as paused by hand");
    var held = New("Night", DownloadStatus.Queued);
    await set.StartOrHoldAsync(held);

    var renamed = Night("Late");
    renamed.RenamedFrom = "Night";
    await set.ConfigureAsync(s = new AppSettings { Queues = [renamed, Night("Other")] });
    Check(held.QueueName == "Late" && running.QueueName == "Late" && set.IsHeld(held) && !started.Contains(held), "a rename keeps downloads waiting");
    Check(running.Status == DownloadStatus.Paused, "and paused");
    await set.MoveAsync(moved, "");
    Check(moved.Status == DownloadStatus.Downloading, "moving to an open queue goes on");

    // "Other" deleted and "Late" renamed to "Other" in one go: the deleted queue's downloads go to Main.
    var orphan = New("Other", DownloadStatus.Queued);
    await set.StartOrHoldAsync(orphan);
    var tookName = Night("Other");
    tookName.RenamedFrom = "Late";
    await set.ConfigureAsync(new AppSettings { Queues = [tookName] });
    Check(orphan.QueueName == "" && started.Contains(orphan), "a deleted queue's downloads do not follow its name");
    Check(held.QueueName == "Other" && set.IsHeld(held), "the renamed queue's do");
    await set.ConfigureAsync(new AppSettings());
    Check(running.Status == DownloadStatus.Downloading && started.Contains(held), "deleting the queue lets everything go on");
});

await Run("idle limit rule", () =>
{
    Check(IdleDetector.EffectiveLimitKbps(500, true, 5, TimeSpan.FromMinutes(6)) == 0, "idle lifts it");
    Check(IdleDetector.EffectiveLimitKbps(500, true, 5, TimeSpan.FromMinutes(4)) == 500, "in use keeps it");
    Check(IdleDetector.EffectiveLimitKbps(500, true, 5, null) == 500, "unknown counts as in use");
    Check(IdleDetector.EffectiveLimitKbps(500, false, 5, TimeSpan.FromHours(1)) == 500, "option off");
    if (OperatingSystem.IsWindows())
        Check(IdleDetector.GetIdleTime() is { } idle && idle >= TimeSpan.Zero && idle < TimeSpan.FromDays(40), "Windows reports an idle time");
    return Task.CompletedTask;
});

await Run("saved list: states, cookies stay off the disk, damaged file", () =>
{
    var list = new List<DownloadItem>
    {
        new() { Url = "https://e.test/run.bin", Kind = DownloadKind.DirectFile, Status = DownloadStatus.Downloading, SpeedLimitKbps = 77, QueueName = "Media" },
        new() { Url = "https://e.test/pause.bin", Kind = DownloadKind.DirectFile, Status = DownloadStatus.Paused },
        new() { Url = "https://e.test/login.bin", Kind = DownloadKind.DirectFile, Status = DownloadStatus.Queued, RequestHeaders = new Dictionary<string, string> { ["Cookie"] = "secret=1" } },
        new() { Url = "https://e.test/done.bin", Kind = DownloadKind.DirectFile, Status = DownloadStatus.Completed },
        new() { Url = "https://e.test/ig", Kind = DownloadKind.Instagram, InstagramCookieFile = "x" }
    };
    using var store = new QueueStore("store-test.json", () => list, unfinishedOnly: true);
    store.SaveNow();
    var path = Path.Combine(dataDir, "store-test.json");
    Check(!File.ReadAllText(path).Contains("secret"), "no cookies on disk");
    var back = store.Load().Select(x => QueueStore.ToItem(x, "needs browser")).ToList();
    Check(back.Count == 3, $"unfinished only ({back.Count})");
    Check(back[0] is { Status: DownloadStatus.Queued, SpeedLimitKbps: 77, QueueName: "Media" } && back[0].Id == list[0].Id, "running → queued");
    Check(back[1].Status == DownloadStatus.Paused, "paused stays paused");
    Check(back[2] is { Status: DownloadStatus.Failed, ErrorMessage: "needs browser" }, "cookies needed → failed with the reason");
    File.WriteAllText(path, "[{broken");
    Check(store.Load().Count == 0 && Directory.GetFiles(dataDir, "store-test.json.*.bad").Length == 1, "damaged file kept aside");
    return Task.CompletedTask;
});

// ---- HTTPS ------------------------------------------------------------------------------------

await Run("HTTPS: same port, stable certificate, plain HTTP rules", async () =>
{
    var pfx = Path.Combine(runDir, "cert", "test.pfx");
    string fingerprint;
    using (var first = RemoteCertificate.LoadOrCreate(["nas.local"], pfx))
        fingerprint = RemoteCertificate.Fingerprint(first);
    using var secure = new RemoteServer(host, token, certificate: RemoteCertificate.LoadOrCreate(null, pfx), linkHost: "nas.local:8443");
    Check(secure.Fingerprint == fingerprint, "the certificate is kept");
    Check(secure.PairingLinks() is [var link] && link == $"https://nas.local:8443/#token={token}", "pairing link");
    Check(secure.TryStart(0, false, out var error), $"start: {error}");

    string? seen = null;
    using var tls = new HttpClient(new SocketsHttpHandler
    {
        SslOptions = { RemoteCertificateValidationCallback = (_, c, _, _) => { seen = RemoteCertificate.Fingerprint(new System.Security.Cryptography.X509Certificates.X509Certificate2(c!)); return true; } }
    });
    tls.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    using var list = await tls.GetAsync($"https://127.0.0.1:{secure.Port}/api/v1/downloads");
    Check(list.StatusCode == HttpStatusCode.OK && seen == fingerprint, $"API over HTTPS {(int)list.StatusCode}");
    using var local = await paired.GetAsync($"http://127.0.0.1:{secure.Port}/api/v1/downloads");
    Check(local.StatusCode == HttpStatusCode.OK, "plain HTTP still works on this computer");

    HttpRequestData From(string path) => new("GET", path, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "192.168.1.5:45781", ["Authorization"] = "Bearer " + token }, [], "192.168.1.9");
    var page = await secure.AnswerAsync(From("/"), encrypted: false);
    Check(page is { StatusCode: 307, Location: "https://192.168.1.5:45781/" }, $"page redirects ({page.StatusCode} {page.Location})");
    Check((await secure.AnswerAsync(From("/api/v1/downloads"), encrypted: false)).StatusCode == 403, "API refuses plain HTTP from the network");
    Check((await secure.AnswerAsync(From("/api/v1/downloads"), encrypted: true)).StatusCode == 200, "and accepts HTTPS");

    var server = $"https://127.0.0.1:{secure.Port}";
    var (unknown, _, hint) = await RunCli(["list", "--server", server, "--token", token]);
    Check(unknown == 3 && hint.Contains(fingerprint), $"unknown certificate is refused with its fingerprint: {hint}");
    var (wrong, _, _) = await RunCli(["list", "--server", server, "--token", token, "--fingerprint", new string('0', 64)]);
    Check(wrong == 3, $"wrong fingerprint → {wrong}");
    // Without a scheme another computer is only asked over HTTPS; the plain server never sees a request.
    var (plain, _, plainErr) = await RunCli(["list", "--server", $"{Environment.MachineName}:{remote.Port}", "--token", token]);
    Check(plain == 3, $"no silent plain HTTP ({plain} {plainErr})");
    var (unsafePin, _, _) = await RunCli(["list", "--server", $"http://127.0.0.1:{secure.Port}", "--token", token, "--fingerprint", fingerprint]);
    Check(unsafePin == 2, "a fingerprint over plain HTTP is refused");
    var (right, _, problem) = await RunCli(["list", "--server", server, "--token", token, "--fingerprint", fingerprint]);
    Check(right == 0, $"right fingerprint → {right} {problem}");
});

await Run("pairing QR code", () =>
{
    var png = RemoteQr.Png($"https://192.168.1.5:45781/#token={token}");
    Check(png.Length > 200 && png[1] == 'P' && png[2] == 'N' && png[3] == 'G', "PNG");
    var lines = RemoteQr.Text("https://192.168.1.5/").TrimEnd('\n').Split('\n');
    Check(lines.Length > 10 && lines.All(l => l.Length == lines[0].Length), "text code is a block");
    return Task.CompletedTask;
});

// ---- native messaging -------------------------------------------------------------------------

await Run("native messaging host", async () =>
{
    Check(NativeHost.OriginFromArguments(["chrome-extension://abcdefghijklmnopabcdefghijklmnop/", "--parent-window=1"]) == "chrome-extension://abcdefghijklmnopabcdefghijklmnop", "Chromium start");
    Check(NativeHost.OriginFromArguments(["/x/com.downloadmaster.bridge.json", NativeHost.FirefoxExtensionId]) is not null, "Firefox start");
    Check(NativeHost.OriginFromArguments(["get", "https://e.test/a"]) is null, "normal start");
    Check(NativeHost.IsExtensionId(ExtensionTrust.UnpackedExtensionId(runDir)), "unpacked id shape");

    async Task<List<System.Text.Json.Nodes.JsonNode>> Talk(params string[] messages)
    {
        using var input = new MemoryStream();
        foreach (var bytes in messages.Select(Encoding.UTF8.GetBytes))
        {
            input.Write(BitConverter.GetBytes(bytes.Length));
            input.Write(bytes);
        }

        input.Position = 0;
        using var output = new MemoryStream();
        await NativeHost.RunAsync("chrome-extension://abc", input, output, CancellationToken.None);
        var replies = new List<System.Text.Json.Nodes.JsonNode>();
        var all = output.ToArray();
        for (var at = 0; at < all.Length;)
        {
            var length = BitConverter.ToInt32(all, at);
            replies.Add(System.Text.Json.Nodes.JsonNode.Parse(all.AsSpan(at + 4, length))!);
            at += 4 + length;
        }

        return replies;
    }

    var refused = await Talk("""{"id":7,"method":"POST","path":"/activate","body":{"args":["/d","https://e.test"]}}""", "[1]");
    Check((int?)refused.First(r => (int?)r["id"] == 7)["status"] == 404, "command lines are not relayed");
    Check(refused.Any(r => r["id"] is null && (int?)r["status"] == 400), "junk answered");

    using var bridge = new LocalBridgeServer(() => new BridgeStatus { Version = "9.9.9" });
    BridgeDownloadRequest? caught = null;
    bridge.DownloadRequested += r => caught = r;
    if (!bridge.TryStart(out var error))
    {
        Console.WriteLine($"       (relay skipped: {error})");
        return;
    }

    var replies = await Talk(
        """{"id":1,"method":"GET","path":"/status?ext=2.3.0"}""",
        """{"id":2,"method":"POST","path":"/download","body":{"url":"https://e.test/f.zip","cookies":"a=b"}}""",
        """{"id":3,"method":"POST","path":"/cookies","body":{"domain":"instagram.com","cookies":[]}}""",
        """{"id":4,"method":"START"}""");
    System.Text.Json.Nodes.JsonNode Reply(int id) => replies.Single(r => (int?)r["id"] == id);
    Check((int?)Reply(1)["status"] == 200 && (string?)Reply(1)["body"]!["version"] == "9.9.9", "status relayed");
    Check((int?)Reply(2)["status"] == 202 && caught is { Url: "https://e.test/f.zip", Cookies: "a=b" }, "download relayed");
    Check((int?)Reply(3)["status"] == 409, "app's refusals come back");
    Check((int?)Reply(4)["status"] == 200, "START with the app running");
    Check(bridge.ExtensionVersion == "2.3.0", "counts as the extension");
});

// ---- the real CLI process ------------------------------------------------------------------

await Run("downloadmaster-cli get downloads and prints the path", async () =>
{
    var data = MakeData(5 * 1024 * 1024 + 3, seed: 11);
    files.Files["/cli/file.bin"] = data;
    var outDir = Path.Combine(runDir, "cli-get");
    var (code, stdout, stderr) = await RunCli(["get", files.Url("/cli/file.bin"), "-o", outDir, "-c", "4", "--sha256", "-q"]);
    Check(code == 0, $"exit {code}: {stderr}");
    var path = Path.Combine(outDir, "file.bin");
    Check(stdout.Contains(path), $"stdout has the path: {stdout}");
    Check(stdout.Contains("SHA-256 " + Sha(data)), "stdout has the SHA-256");
    Check(File.Exists(path) && Sha(File.ReadAllBytes(path)) == Sha(data), "content matches");
});

await Run("get skips the app's background after-download steps", async () =>
{
    // With extraction on in the app's settings, 'get' must still finish cleanly and leave the zip alone
    // (it exits at "Completed", so a background extraction would be cut off half-way).
    using (var zipBytes = new MemoryStream())
    {
        using (var zip = new System.IO.Compression.ZipArchive(zipBytes, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("inside.txt");
            await using var writer = new StreamWriter(entry.Open());
            await writer.WriteAsync("hello");
        }

        files.Files["/cli/pack.zip"] = zipBytes.ToArray();
    }

    var settingsPath = Path.Combine(dataDir, "settings.json");
    var before = File.Exists(settingsPath) ? await File.ReadAllTextAsync(settingsPath) : null;
    await File.WriteAllTextAsync(settingsPath, "{\"ExtractArchivesWhenDone\":true,\"ScanDownloadsWithAntivirus\":true}");
    try
    {
        var outDir = Path.Combine(runDir, "cli-zip");
        var (code, _, stderr) = await RunCli(["get", files.Url("/cli/pack.zip"), "-o", outDir, "-q"]);
        Check(code == 0, $"exit {code}: {stderr}");
        Check(File.Exists(Path.Combine(outDir, "pack.zip")), "zip downloaded");
        Check(Directory.GetDirectories(outDir).Length == 0, "nothing extracted by 'get'");
    }
    finally
    {
        if (before is null) File.Delete(settingsPath); else await File.WriteAllTextAsync(settingsPath, before);
    }
});

await Run("downloadmaster-cli exit codes", async () =>
{
    var (usage, _, _) = await RunCli(["get"]);
    Check(usage == 2, $"usage error → {usage}");
    files.Forbidden["/cli/forbidden.bin"] = true;
    files.Files["/cli/forbidden.bin"] = MakeData(1000, 3);
    var (failed, _, err) = await RunCli(["get", files.Url("/cli/forbidden.bin"), "-o", Path.Combine(runDir, "cli-fail"), "-q"]);
    Check(failed == 1, $"403 → exit {failed} ({err.Trim()})");
    var (help, helpOut, _) = await RunCli(["--help"]);
    Check(help == 0 && helpOut.Contains("serve"), "help");
});

await Run("get continues a killed download; --restart and changed files", async () =>
{
    var data = MakeData(6 * 1024 * 1024, seed: 31);
    const string path = "/cli/resume.bin";
    files.Files[path] = data;
    files.LastModified[path] = "Wed, 01 Jan 2025 10:00:00 GMT";
    var outDir = Path.Combine(runDir, "cli-resume");

    async Task Interrupt()
    {
        files.Throttle = (p, _) => p == path ? 256 * 1024 : 0;
        using var process = StartCli(["get", files.Url(path), "-o", outDir, "-c", "4", "-q"]);
        await Until(() => SavedBytes() > 1024 * 1024, 20);
        process.Kill();
        await process.WaitForExitAsync();
        files.Throttle = (_, _) => 0;
    }

    long SavedBytes() => FileDownloadStateStore.FindStates(files.Url(path)).Select(x => x.Segments.Sum(g => g.Downloaded)).DefaultIfEmpty(0).Max();

    await Interrupt();
    var saved = SavedRanges(path);
    var before = files.Log.Count;
    var (code, stdout, stderr) = await RunCli(["get", files.Url(path), "-o", outDir]);
    var target = Path.Combine(outDir, "resume.bin");
    Check(code == 0 && stderr.Contains("Continuing resume.bin"), $"exit {code}: {stderr}");
    Check(stdout.Trim() == target && Sha(File.ReadAllBytes(target)) == Sha(data), "content matches");
    CheckOnlyRestRequested(path, saved, before);
    Check(!Directory.GetFiles(outDir, "*.part").Any(), "no .part left");

    File.Delete(target);
    await Interrupt();
    files.LastModified[path] = "Thu, 02 Jan 2025 10:00:00 GMT";
    data[5] ^= 1;
    var (changed, _, why) = await RunCli(["get", files.Url(path), "-o", outDir, "-q"]);
    Check(changed == 1 && why.Contains("different file"), $"a changed file is not mixed ({changed}: {why})");
    var (restart, restartOut, restartErr) = await RunCli(["get", files.Url(path), "-o", outDir, "-q", "--restart"]);
    Check(restart == 0 && Sha(File.ReadAllBytes(restartOut.Trim())) == Sha(data), $"--restart {restart} {restartErr}");
});

await Run("serve: pause, resume, cancel, and the queue survives a kill", async () =>
{
    // Per connection (8 of them): about 15 s per file, so nothing finishes before it is paused, cancelled or killed.
    files.Throttle = (p, _) => p.StartsWith("/srv/") ? 25 * 1024 : 0;
    var data = MakeData(3 * 1024 * 1024, seed: 32);
    foreach (var name in new[] { "a", "b", "c" })
        files.Files[$"/srv/{name}.bin"] = data;
    var serveDir = Path.Combine(runDir, "serve");
    var port = FreePort();
    const string serveToken = "0123456789abcdef0123456789abcdef";
    string[] serve = ["serve", "-p", $"{port}", "-o", serveDir, "--token", serveToken, "--https"];
    string[] to = ["-p", $"{port}", "--token", serveToken];
    using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", serveToken);
    async Task<List<RemoteDownload>> List()
    {
        try { return await client.GetFromJsonAsync("api/v1/downloads", RemoteJsonContext.Default.ListRemoteDownload) ?? []; }
        catch (HttpRequestException) { return []; }
    }

    async Task<RemoteDownload> Row(string name) => (await List()).First(d => d.Url.EndsWith($"/{name}.bin"));

    var server = StartCli(serve);
    try
    {
        await UntilAsync(async () => { try { using var r = await client.GetAsync("/"); return r.IsSuccessStatusCode; } catch (HttpRequestException) { return false; } });
        foreach (var name in new[] { "a", "b", "c" })
            (await client.PostAsJsonAsync("api/v1/downloads", new RemoteAddRequest { Url = files.Url($"/srv/{name}.bin") }, RemoteJsonContext.Default.RemoteAddRequest)).Dispose();
        await UntilAsync(async () => (await List()).Count(d => d.Progress > 3) == 3);
        var b = (await Row("b")).Id;
        var (paused, _, pauseErr) = await RunCli(["pause", b[..8], .. to]);
        Check(paused == 0 && (await Row("b")).Status == "Paused", $"pause {paused} {pauseErr}");
        Check((await RunCli(["pause", b[..8], .. to])).Code == 1, "pausing twice is an error");
        Check((await RunCli(["resume", b[..8], .. to])).Code == 0 && (await Row("b")).Status == "Downloading", "resume");
        Check((await RunCli(["pause", b[..8], .. to])).Code == 0, "pause again");
        Check((await RunCli(["cancel", (await Row("c")).Id[..8], .. to])).Code == 0 && (await Row("c")).Status == "Cancelled", "cancel");
        Check((await RunCli(["cancel", "ffffffffffff", .. to])).Code == 2, "unknown id");
        await Task.Delay(1500); // the list is written within about a second
        server.Kill();
        await server.WaitForExitAsync();
        server.Dispose();

        files.Throttle = (_, _) => 0;
        var saved = SavedRanges("/srv/a.bin");
        var before = files.Log.Count;
        server = StartCli(serve);
        await UntilAsync(async () => (await List()).Any(d => d.Status == "Completed"), 20);
        Check((await List()).Count == 3, "all three are back");
        Check((await Row("a")).Status == "Completed" && Sha(File.ReadAllBytes(Path.Combine(serveDir, "a.bin"))) == Sha(data), "the running one finished");
        CheckOnlyRestRequested("/srv/a.bin", saved, before);
        Check((await Row("b")).Status == "Paused" && (await Row("c")).Status == "Cancelled", "paused and cancelled stay so");
        Check((await RunCli(["resume", b[..8], .. to])).Code == 0, "resume the restored one");
        await UntilAsync(async () => (await Row("b")).Status == "Completed", 15);
        Check(Sha(File.ReadAllBytes(Path.Combine(serveDir, "b.bin"))) == Sha(data), "content matches");
    }
    finally
    {
        files.Throttle = (_, _) => 0;
        try { server.Kill(); } catch { }
        server.Dispose();
    }
});

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failures.Count} failed");
foreach (var failure in failures)
    Console.WriteLine($"  FAIL {failure}");
return failures.Count == 0 ? 0 : 1;

// ---- helpers -------------------------------------------------------------------------------

async Task Run(string name, Func<Task> body)
{
    try
    {
        await body();
        passed++;
        Console.WriteLine($"  ok   {name}");
    }
    catch (Exception ex)
    {
        failures.Add($"{name}: {ex.Message}");
        Console.WriteLine($"  FAIL {name}: {ex.Message}");
    }
}

static async Task<int> ExternalToolRunnerForTests(string exe, params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, CreateNoWindow = true })!;
    await process.WaitForExitAsync();
    return process.ExitCode;
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

static void ExpectUsage(string[] args, string what)
{
    try
    {
        CliArguments.Parse(args);
    }
    catch (CliUsageException)
    {
        return;
    }

    throw new Exception($"{what} should be a usage error");
}

(DownloadManager Manager, SettingsService Settings) NewManager()
{
    var s = new SettingsService();
    s.Load();
    s.Current.FileDownloadConnections = 2;
    s.Current.SpeedLimitKbps = 0;
    return (new DownloadManager(s) { ComputeChecksums = false }, s);
}

// Byte ranges of a link that are safely on disk according to the resume state.
List<(long From, long To)> SavedRanges(string path) =>
    FileDownloadStateStore.FindStates(files.Url(path)).First().Segments
        .Where(g => g.Downloaded > 0).Select(g => (g.Start, g.Start + g.Downloaded)).ToList();

// Judged by the ranges asked for: bytes the server wrote also include what died in socket buffers.
void CheckOnlyRestRequested(string path, List<(long From, long To)> saved, int logStart)
{
    var requests = files.Log.Skip(logStart).Where(r => r.Path == path).ToList();
    Check(saved.Count > 0 && requests.Count > 0, $"{saved.Count} saved ranges, {requests.Count} requests");
    var again = requests.Where(r => saved.Any(s => (r.RangeStart ?? 0) < s.To && (r.RangeEnd ?? long.MaxValue) >= s.From)).ToList();
    Check(again.Count == 0, $"saved bytes were requested again: {string.Join(", ", again.Select(r => $"{r.RangeStart}-{r.RangeEnd}"))}");
}

DownloadItem FileItem(string path) =>
    ManagerRemoteHost.CreateItem(files.Url(path), Path.Combine(runDir, "queues"), null, false, new AppSettings { FileDownloadConnections = 2 });

static Task Until(Func<bool> condition, int seconds = 10) => UntilAsync(() => Task.FromResult(condition()), seconds);

static async Task UntilAsync(Func<Task<bool>> condition, int seconds = 10)
{
    var clock = Stopwatch.StartNew();
    while (!await condition())
    {
        if (clock.Elapsed.TotalSeconds > seconds)
            throw new Exception($"timed out after {seconds} s");
        await Task.Delay(50);
    }
}

static int FreePort()
{
    var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

Process StartCli(string[] cliArgs)
{
    var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "downloadmaster-cli.dll"));
    foreach (var arg in cliArgs)
        info.ArgumentList.Add(arg);
    info.Environment[AppPaths.DataDirVariable] = dataDir;
    var process = Process.Start(info)!;
    process.OutputDataReceived += (_, _) => { };
    process.ErrorDataReceived += (_, _) => { };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    return process;
}

async Task<(int Code, string Out, string Err)> RunCli(string[] cliArgs)
{
    var dll = Path.Combine(AppContext.BaseDirectory, "downloadmaster-cli.dll");
    var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    info.ArgumentList.Add(dll);
    foreach (var arg in cliArgs)
        info.ArgumentList.Add(arg);
    info.Environment[AppPaths.DataDirVariable] = dataDir;
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    await process.WaitForExitAsync(timeout.Token);
    return (process.ExitCode, await stdout, await stderr);
}

static async Task<string> RawHeaders(int port, string path)
{
    using var tcp = new System.Net.Sockets.TcpClient();
    await tcp.ConnectAsync(IPAddress.Loopback, port);
    var stream = tcp.GetStream();
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n"));
    using var reader = new StreamReader(stream);
    var text = await reader.ReadToEndAsync();
    return text.Split("\r\n\r\n")[0];
}

static byte[] MakeData(int length, int seed)
{
    var data = new byte[length];
    new Random(seed).NextBytes(data);
    return data;
}

static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "DownloadMaster.slnx")) || File.Exists(Path.Combine(dir.FullName, "DownloadMaster.sln")))
            return dir.FullName;
        dir = dir.Parent;
    }

    return Directory.GetCurrentDirectory();
}

sealed class DirectProgress(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}
