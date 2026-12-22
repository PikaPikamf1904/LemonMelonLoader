#if NET6_0_OR_GREATER
using System;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MelonLoader.InternalUtils
{
    /// <summary>
    /// Verifies HTTPS servers against Android's root certificates. The .NET runtime looks where Linux keeps them and finds
    /// none on Android; accepting every certificate instead would let anyone on the network replace a download.
    /// </summary>
    internal static class AndroidTrust
    {
        // Android 14 and later update the roots through the Conscrypt module; older versions have only the second.
        private static readonly string[] Folders = { "/apex/com.android.conscrypt/cacerts", "/system/etc/security/cacerts" };
        private static readonly Lazy<X509Certificate2Collection> SystemRoots = new Lazy<X509Certificate2Collection>(() => Load(Folders));

        /// <summary>The certificates of the first folder that holds any.</summary>
        internal static X509Certificate2Collection Load(params string[] folders)
        {
            var roots = new X509Certificate2Collection();
            foreach (string folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Directory.GetFiles(folder))
                {
                    try { roots.ImportFromPemFile(file); }
                    catch (CryptographicException) { } // one unreadable file must not remove the others
                    catch (IOException) { }
                }
                if (roots.Count > 0) break;
            }
            return roots;
        }

        internal static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
            => Validate(certificate, chain, errors, errors == SslPolicyErrors.None ? null : SystemRoots.Value);

        /// <summary>A wrong host name or a missing certificate is never accepted; only the chain is built again.</summary>
        internal static bool Validate(X509Certificate certificate, X509Chain chain, SslPolicyErrors errors, X509Certificate2Collection roots)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate == null || roots == null || roots.Count == 0)
                return false;

            using var own = new X509Chain();
            own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            own.ChainPolicy.CustomTrustStore.AddRange(roots);
            own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // as the platform's own HttpClient default
            own.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // server authentication
            if (chain != null)
            {
                // The intermediates the server sent.
                own.ChainPolicy.ExtraStore.AddRange(chain.ChainPolicy.ExtraStore);
                foreach (var element in chain.ChainElements) own.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
            using var leaf = new X509Certificate2(certificate);
            return own.Build(leaf);
        }
    }
}
#endif
