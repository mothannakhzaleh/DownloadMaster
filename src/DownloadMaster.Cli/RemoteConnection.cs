using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using DownloadMaster.Models;
using DownloadMaster.Services.Remote;

namespace DownloadMaster.Cli;

/// <summary>Thrown when the server must not be talked to (unknown certificate, wrong fingerprint).</summary>
public sealed class CliConnectionException(string message) : Exception(message);

/// <summary>
/// Connects to a remote-control server: HTTPS for other computers unless the user typed http://, plain
/// HTTP on this one. The pairing token is only sent after the certificate matched --fingerprint.
/// </summary>
public static class RemoteConnection
{
    public static (HttpClient Http, string Server) Open(CliArguments a, AppSettings settings, string token)
    {
        var server = a.Server ?? $"127.0.0.1:{a.Port ?? settings.RemoteAccessPort}";
        var typedScheme = server.Contains("://", StringComparison.Ordinal);
        var baseUri = typedScheme ? server : $"http://{server}";
        if (!Uri.TryCreate(baseUri.TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new CliUsageException($"--server must look like host:port or https://host:port (got '{server}')");

        // Asking the server over HTTP whether it speaks HTTPS would trust whoever answers, so never do that.
        if (!typedScheme && !uri.IsLoopback)
            uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = uri.Port }.Uri;

        if (a.Fingerprint is not null && uri.Scheme != Uri.UriSchemeHttps)
            throw new CliUsageException("--fingerprint needs an https:// server: over plain HTTP nothing can be checked");

        var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            {
                using var copy = certificate is null ? null : new X509Certificate2(certificate);
                if (copy is null)
                    return false;
                var actual = RemoteCertificate.Fingerprint(copy);
                if (a.Fingerprint is not null)
                {
                    return RemoteCertificate.FingerprintMatches(a.Fingerprint, actual)
                        ? true
                        : throw new CliConnectionException(
                            $"The certificate of {uri.Authority} does not match --fingerprint.\n  expected {a.Fingerprint}\n  got      {actual}");
                }

                return errors == SslPolicyErrors.None
                    ? true
                    : throw new CliConnectionException(
                        $"{uri.Authority} uses a self-signed certificate. Compare this fingerprint with the one the server shows, then add it to the command:\n  --fingerprint {actual}");
            };
        }

        var http = new HttpClient(handler) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (http, uri.Authority);
    }

    /// <summary>The connection error behind an HTTP failure, if we raised one.</summary>
    public static CliConnectionException? Find(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is CliConnectionException found)
                return found;
        }

        return null;
    }

    /// <summary>What to tell the user about a failed connection.</summary>
    public static string Explain(Exception ex, string server) =>
        Find(ex)?.Message
        ?? (ex.InnerException is System.Security.Authentication.AuthenticationException or IOException && !server.Contains("://", StringComparison.Ordinal)
            ? $"{server} does not answer over HTTPS. If that server really uses plain HTTP, ask for it: --server http://{server} (the pairing token is then sent unencrypted)."
            : $"No DownloadMaster server at {server} ({ex.Message}).");
}
