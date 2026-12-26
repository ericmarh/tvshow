using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace TvShow.Sender;

/// <summary>
/// Server side of the TVShow TLS transport (TLS 1.2/1.3, AES-GCM suites).
/// The receiver pins the TVShow Local Root CA embedded in its APK, so a
/// self-signed PC certificate is accepted only when it chains to that CA.
/// </summary>
internal static class TlsTransport
{
    private static readonly Lazy<X509Certificate2> Certificate = new(LoadCertificate);

    private static X509Certificate2 LoadCertificate()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string? resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("tvshow-server.pfx", StringComparison.OrdinalIgnoreCase));
        if (resource == null) throw new InvalidOperationException("缺少内嵌 TLS 服务端证书");
        using Stream? stream = assembly.GetManifestResourceStream(resource);
        if (stream == null) throw new InvalidOperationException("无法读取内嵌 TLS 服务端证书");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        // Schannel's SslStream server cannot use ephemeral private keys; load
        // into the current user's key store instead.
        return X509CertificateLoader.LoadPkcs12(ms.ToArray(), "tvshow-local",
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public static async Task<SslStream> AcceptAsync(TcpClient client, CancellationToken token)
    {
        var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificate = Certificate.Value,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            AllowRenegotiation = false
        };
        try
        {
            await ssl.AuthenticateAsServerAsync(options, token);
            return ssl;
        }
        catch
        {
            ssl.Dispose();
            throw;
        }
    }
}
