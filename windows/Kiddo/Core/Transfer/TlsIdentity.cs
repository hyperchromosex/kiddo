using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Kiddo.Core.Transfer
{
    /// <summary>
    /// El certificado de kiddo para conexiones cifradas (HTTPS) en la red de la casa.
    /// Se crea una sola vez y se guarda protegido con la cuenta de Windows (DPAPI),
    /// así el teléfono siempre reconoce al mismo PC.
    /// </summary>
    internal static class TlsIdentity
    {
        private const string PfxPassword = "kiddo";
        private static readonly string FilePath = Path.Combine(AppPaths.DataDir, "identity.bin");

        public static X509Certificate2 LoadOrCreate()
        {
            AppPaths.EnsureDataDir();
            try
            {
                if (File.Exists(FilePath))
                {
                    var pfx = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
                    var cert = new X509Certificate2(pfx, PfxPassword, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                    if (cert.HasPrivateKey && cert.NotAfter > DateTime.Now.AddDays(30)) return cert;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Certificado guardado ilegible; se crea uno nuevo", ex);
            }

            var created = Create();
            try
            {
                var bytes = created.Export(X509ContentType.Pfx, PfxPassword);
                File.WriteAllBytes(FilePath, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                // Recargar desde el PFX: Windows (Schannel) necesita la llave en ese formato.
                return new X509Certificate2(bytes, PfxPassword, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo guardar el certificado", ex);
                return created;
            }
        }

        private static X509Certificate2 Create()
        {
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.PersistKeyInCsp = false;
                var request = new CertificateRequest("CN=kiddo", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var now = DateTimeOffset.UtcNow;
                using (var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10)))
                {
                    var pfx = cert.Export(X509ContentType.Pfx, PfxPassword);
                    return new X509Certificate2(pfx, PfxPassword, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                }
            }
        }

        /// <summary>Huella SHA‑256 del certificado (así identifica LocalSend a cada equipo).</summary>
        public static string Fingerprint(X509Certificate2 cert)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(cert.RawData);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
