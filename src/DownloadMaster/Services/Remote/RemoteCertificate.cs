using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DownloadMaster.Services.Remote;

/// <summary>
/// The self-signed certificate of the remote page. Created on first use and kept in the data folder, so
/// its fingerprint stays the same and a paired device can recognize this computer.
/// </summary>
public static class RemoteCertificate
{
    // Browsers and iOS reject certificates that are valid for more than 825 days.
    private const int ValidDays = 820;
    private static readonly Lock Gate = new();

    public static string DefaultPath => Path.Combine(AppPaths.DataDir, "remote-certificate.pfx");

    public static X509Certificate2 LoadOrCreate(IEnumerable<string>? extraHosts = null, string? path = null)
    {
        path ??= DefaultPath;
        lock (Gate)
        {
            if (TryLoad(path) is { } existing)
                return existing;

            var pfx = Create(extraHosts ?? []);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // private key inside
            using (var file = new FileStream(temp, options))
                file.Write(pfx);
            File.Move(temp, path, overwrite: true);
            return X509CertificateLoader.LoadPkcs12(pfx, null);
        }
    }

    /// <summary>SHA-256 of the certificate the way browsers show it: AB:CD:…</summary>
    public static string Fingerprint(X509Certificate2 certificate) =>
        string.Join(':', certificate.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));

    /// <summary>Compares fingerprints regardless of colons, spaces and case.</summary>
    public static bool FingerprintMatches(string expected, string actual)
    {
        static string Clean(string value) => new(value.Where(char.IsAsciiHexDigit).Select(char.ToUpperInvariant).ToArray());
        var wanted = Clean(expected);
        return wanted.Length == 64 && wanted == Clean(actual);
    }

    private static X509Certificate2? TryLoad(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null);
            if (certificate.HasPrivateKey && certificate.NotAfter > DateTime.Now.AddDays(14))
                return certificate;
            certificate.Dispose();
        }
        catch (CryptographicException)
        {
            // damaged: make a new one
        }

        return null;
    }

    private static byte[] Create(IEnumerable<string> extraHosts)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DownloadMaster remote access", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in extraHosts.Concat(RemoteServer.LocalNetworkAddresses())
                     .Concat(["localhost", "127.0.0.1", Environment.MachineName])
                     .Where(h => !string.IsNullOrWhiteSpace(h))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IPAddress.TryParse(host, out var ip))
                names.AddIpAddress(ip);
            else if (Uri.CheckHostName(host) == UriHostNameType.Dns)
                names.AddDnsName(host);
        }

        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(ValidDays - 1));
        return certificate.Export(X509ContentType.Pkcs12);
    }
}
