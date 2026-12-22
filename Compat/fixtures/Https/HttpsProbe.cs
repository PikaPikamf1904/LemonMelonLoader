using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace FixtureHttps;

/// <summary>
/// Real HTTPS requests to a server in this process, one per kind of certificate. Used by the host tests and by the fixture
/// mod, so the same cases run on the computer and inside a game.
/// </summary>
public static class HttpsProbe
{
    /// <summary>(certificate, chain, errors, trusted roots) -> accepted.</summary>
    public delegate bool Check(X509Certificate certificate, X509Chain chain, SslPolicyErrors errors, X509Certificate2Collection roots);

    public static readonly string[] Cases =
        { "trusted", "untrusted-issuer", "self-signed", "expired", "not-yet-valid", "wrong-host-name", "damaged-signature", "client-only" };

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <returns>Null if the case behaved as it must, otherwise what went wrong.</returns>
    public static string Run(string name, Check check)
    {
        using var root = Authority("Probe Root");
        using var certificate = Certificate(name, root);
        bool asked = false;
        using var handler = new SocketsHttpHandler { UseProxy = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, c, chain, errors) =>
        {
            asked = true;
            return check(c, chain, errors, new X509Certificate2Collection(root));
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(() => Serve(listener, certificate));
        string outcome;
        try
        {
            outcome = client.GetStringAsync($"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/").GetAwaiter().GetResult() == "ok" ? "accepted" : "damaged answer";
        }
        catch (HttpRequestException e) when (e.InnerException is AuthenticationException) { outcome = "refused"; }
        catch (Exception e) { outcome = e.GetBaseException().ToString(); }
        finally { listener.Stop(); }
        server.Wait(5000);

        if (!asked) return "the certificate was never checked: " + outcome;
        string expected = name == "trusted" ? "accepted" : "refused";
        return outcome == expected ? null : $"expected {expected}, got {outcome}";
    }

    private static void Serve(TcpListener listener, X509Certificate2 certificate)
    {
        try
        {
            using var socket = listener.AcceptTcpClient();
            using var stream = new SslStream(socket.GetStream());
            stream.AuthenticateAsServer(certificate);
            stream.Read(new byte[4096], 0, 4096);
            stream.Write(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
        }
        catch (Exception) { } // the client hangs up when it refuses the certificate
    }

    private static X509Certificate2 Authority(string name)
    {
        var request = new CertificateRequest("CN=" + name, RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(30));
    }

    private static X509Certificate2 Certificate(string name, X509Certificate2 root)
    {
        var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=probe", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name == "wrong-host-name" ? "other.test" : "localhost");
        request.CertificateExtensions.Add(names.Build());
        string usage = name == "client-only" ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1";
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(usage) }, false));

        DateTimeOffset from = Now.AddDays(name == "not-yet-valid" ? 2 : -5), until = Now.AddDays(name == "expired" ? -1 : 5);
        if (name == "self-signed") return Usable(request.CreateSelfSigned(from, until));
        using var other = name == "untrusted-issuer" ? Authority("Other Root") : null;
        byte[] raw = request.Create(other ?? root, from, until, new byte[] { 1, 2, 3, 4 }).RawData;
        if (name == "damaged-signature") raw[raw.Length - 1] ^= 1;
        return Usable(new X509Certificate2(raw).CopyWithPrivateKey(key));
    }

    private static X509Certificate2 Usable(X509Certificate2 certificate) => new(certificate.Export(X509ContentType.Pfx));
}
