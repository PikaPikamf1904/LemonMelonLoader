using System;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MelonLoader.InternalUtils;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    public sealed class AndroidTrustTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("roots").FullName;
        private readonly X509Certificate2 _root, _leaf, _stranger;

        public AndroidTrustTests()
        {
            _root = Root("Test Root");
            _stranger = Leaf(Root("Other Root"), DateTimeOffset.UtcNow.AddDays(1));
            _leaf = Leaf(_root, DateTimeOffset.UtcNow.AddDays(1));
            // Android's files hold the PEM block followed by a text description.
            File.WriteAllText(Path.Combine(_folder, "1234abcd.0"), _root.ExportCertificatePem() + "\nCertificate:\n    Data:\n");
            File.WriteAllText(Path.Combine(_folder, "broken.0"), "-----BEGIN CERTIFICATE-----\nnot base64\n-----END CERTIFICATE-----\n");
        }

        public void Dispose() => Directory.Delete(_folder, true);

        private static X509Certificate2 Root(string name)
        {
            var request = new CertificateRequest("CN=" + name, RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(30));
        }

        private static X509Certificate2 Leaf(X509Certificate2 issuer, DateTimeOffset until)
        {
            var request = new CertificateRequest("CN=example.test", RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-2), until, new byte[] { 1, 2, 3, 4 });
        }

        private bool Check(X509Certificate2 certificate, SslPolicyErrors errors = SslPolicyErrors.RemoteCertificateChainErrors)
            => AndroidTrust.Validate(certificate, null, errors, AndroidTrust.Load(Path.Combine(_folder, "missing"), _folder));

        [Fact] public void LoadsReadableRootsOnly() => Assert.Single(AndroidTrust.Load(_folder));
        [Fact] public void AcceptsAChainToAnAndroidRoot() => Assert.True(Check(_leaf));
        [Fact] public void RefusesAnUnknownIssuer() => Assert.False(Check(_stranger));
        [Fact] public void RefusesAnExpiredCertificate() => Assert.False(Check(Leaf(_root, DateTimeOffset.UtcNow.AddDays(-1))));
        [Fact] public void RefusesAWrongHostName()
            => Assert.False(Check(_leaf, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors));
        [Fact] public void RefusesWithoutRoots()
            => Assert.False(AndroidTrust.Validate(_leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, new X509Certificate2Collection()));

        [Theory]
        [MemberData(nameof(ProbeCases))]
        public void HttpsConnections(string name) => Assert.Null(FixtureHttps.HttpsProbe.Run(name, AndroidTrust.Validate));
        public static System.Collections.Generic.IEnumerable<object[]> ProbeCases()
            => System.Linq.Enumerable.Select(FixtureHttps.HttpsProbe.Cases, name => new object[] { name });

        // The probe itself must be able to fail: the old "accept everything" has to be caught.
        [Fact] public void ProbeNoticesAcceptingEverything()
            => Assert.All(FixtureHttps.HttpsProbe.Cases, name => Assert.Equal(name == "trusted", FixtureHttps.HttpsProbe.Run(name, (_, _, _, _) => true) == null));

        [Fact] public void KeepsThePlatformsApproval() => Assert.True(AndroidTrust.Validate(_stranger, null, SslPolicyErrors.None, null));
    }
}
