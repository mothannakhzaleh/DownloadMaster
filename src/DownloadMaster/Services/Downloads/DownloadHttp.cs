using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace DownloadMaster.Services;

/// <summary>
/// HTTP requests of the file engine. Follows redirects itself, so the browser's cookies and login headers
/// stay with the site they came from, and gives up on servers that go silent instead of waiting for hours.
/// </summary>
internal static class DownloadHttp
{
    private const int MaxRedirects = 20;

    /// <summary>Longest wait for a server to start answering (some prepare the file first).</summary>
    public static TimeSpan ResponseTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Longest silence in the middle of a download before the connection counts as dead.</summary>
    public static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Http = CreateClient(useCookies: true);

    // Used when the browser supplies its own Cookie header, which a cookie-jar handler would override.
    private static readonly HttpClient HttpBrowserCookies = CreateClient(useCookies: false);

    /// <summary>GET that returns as soon as the headers are in. Throws <see cref="TimeoutException"/> when none arrive.</summary>
    public static async Task<HttpResponseMessage> GetAsync(
        string url,
        RangeHeaderValue? range,
        IReadOnlyDictionary<string, string>? browserHeaders,
        CancellationToken ct)
    {
        var first = new Uri(url);
        var current = first;
        // Once a redirect has left the site, coming back does not bring the login back: the address is the other site's choice.
        var sendCookies = true;
        var sendOthers = true;
        for (var hop = 0; ; hop++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Range = range;
            var hasCookie = AddBrowserHeaders(request, browserHeaders, sendCookies, sendOthers);
            var response = await SendAsync(hasCookie ? HttpBrowserCookies : Http, request, ct).ConfigureAwait(false);

            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } location)
                return response;

            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            // Not followed, like HttpClient: other schemes, and https → http.
            if (next.Scheme is not ("http" or "https") || (current.Scheme == "https" && next.Scheme == "http"))
                return response;

            response.Dispose();
            if (hop >= MaxRedirects)
                throw new InvalidOperationException("The link redirects too many times.");

            sendCookies = sendCookies && MaySendCookies(first, next);
            sendOthers = sendOthers && SameOrigin(first, next);
            current = next;
        }
    }

    /// <summary>A short text file. Throws HttpRequestException with the status when the server refuses it.</summary>
    public static async Task<string> ReadTextAsync(string url, int maxBytes, CancellationToken ct)
    {
        using var response = await GetAsync(url, null, null, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var text = new MemoryStream();
        var buffer = new byte[8 * 1024];
        int read;
        while ((read = await ReadAsync(body, buffer, stall, ct).ConfigureAwait(false)) > 0)
        {
            text.Write(buffer, 0, read);
            if (text.Length > maxBytes)
                throw new InvalidDataException("The answer is larger than it can be.");
        }

        return System.Text.Encoding.UTF8.GetString(text.ToArray());
    }

    /// <summary>
    /// Reads from a response body. Throws <see cref="DownloadStalledException"/> after <see cref="StallTimeout"/>
    /// without a byte. <paramref name="stall"/> is linked to the download's token and reused for every read.
    /// </summary>
    public static async ValueTask<int> ReadAsync(Stream body, Memory<byte> buffer, CancellationTokenSource stall, CancellationToken ct)
    {
        stall.CancelAfter(StallTimeout);
        try
        {
            return await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (stall.IsCancellationRequested && !ct.IsCancellationRequested
            && ex is OperationCanceledException or IOException)
        {
            throw new DownloadStalledException(ex);
        }
        finally
        {
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Same host, or a host below it: login.example.com → files of example.com stay out, example.com → dl.example.com is in.</summary>
    internal static bool MaySendCookies(Uri from, Uri to)
    {
        if (from.Scheme == "https" && to.Scheme != "https")
            return false;
        if (string.Equals(from.IdnHost, to.IdnHost, StringComparison.OrdinalIgnoreCase))
            return true;
        if (from.HostNameType != UriHostNameType.Dns || to.HostNameType != UriHostNameType.Dns)
            return false;

        var site = from.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? from.IdnHost[4..] : from.IdnHost;
        return site.Contains('.')
            && (string.Equals(to.IdnHost, site, StringComparison.OrdinalIgnoreCase)
                || to.IdnHost.EndsWith("." + site, StringComparison.OrdinalIgnoreCase));
    }

    private static bool SameOrigin(Uri a, Uri b) =>
        a.Scheme == b.Scheme && a.Port == b.Port && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns whether a Cookie header was added.</summary>
    private static bool AddBrowserHeaders(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string>? headers,
        bool sendCookies,
        bool sendOthers)
    {
        var hasCookie = false;
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value) || IsRestrictedHeader(name))
                continue;

            var isCookie = name.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
            if (isCookie ? !sendCookies : !sendOthers && !IsHarmlessHeader(name))
                continue;

            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
            hasCookie |= isCookie;
        }

        return hasCookie;
    }

    // Everything else (Authorization, X-…-Token) may be a login and stays with the first site.
    private static bool IsHarmlessHeader(string name) =>
        name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Referer", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Accept", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Accept-Language", StringComparison.OrdinalIgnoreCase);

    // Headers the HTTP stack manages itself; forwarding them from the browser would break requests.
    private static bool IsRestrictedHeader(string name) =>
        name.Equals("Host", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Range", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ResponseTimeout);
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The server did not answer in time.", ex);
        }
    }

    private static HttpClient CreateClient(bool useCookies)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = false,
            UseCookies = useCookies,
            ConnectTimeout = TimeSpan.FromSeconds(30)
        };
        if (useCookies)
            handler.CookieContainer = new CookieContainer();

        // The limits above are per answer and per read; a whole download may take days.
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");
        return client;
    }
}

/// <summary>The server kept the connection open but stopped sending.</summary>
public sealed class DownloadStalledException(Exception? inner = null)
    : IOException("The server stopped sending data.", inner);
