using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Kiddo.Core.Transfer
{
    /// <summary>Un archivo que el PC ofrece al teléfono.</summary>
    internal sealed class OfferFile
    {
        public string Id = "";
        /// <summary>Nombre que verá el teléfono, con subcarpetas separadas por "/" si venía de una carpeta.</summary>
        public string Name = "";
        public string LocalPath = "";
        public long Size;
        /// <summary>Clave de un solo uso para descargarlo (solo la conoce la app kiddo, por el enlace cifrado).</summary>
        public string Token = "";
    }

    internal sealed class Offer
    {
        public string Id = "";
        public List<OfferFile> Files = new List<OfferFile>();
        public long TotalBytes => Files.Sum(f => f.Size);
        public DateTime Expires;
    }

    /// <summary>
    /// Envíos del PC al teléfono por la app kiddo (sin modo de depuración): el PC le avisa a la app
    /// qué archivos hay y cada uno con su clave; la app los descarga por HTTPS del PC.
    /// </summary>
    internal sealed class OfferStore
    {
        public const int MaxFiles = 2000;
        private readonly object _lock = new object();
        private readonly Dictionary<string, Offer> _offers = new Dictionary<string, Offer>();

        /// <summary>Prepara un envío (las carpetas se recorren completas). Null si no hay nada que enviar.</summary>
        public Offer Create(IEnumerable<string> paths, TimeSpan lifetime)
        {
            var offer = new Offer { Id = NewToken(), Expires = DateTime.UtcNow + lifetime };
            int n = 0;
            foreach (var raw in paths)
            {
                var path = raw.TrimEnd('\\', '/');
                if (File.Exists(path))
                {
                    Add(offer, path, Path.GetFileName(path), ref n);
                }
                else if (Directory.Exists(path))
                {
                    var top = Path.GetFileName(path);
                    if (string.IsNullOrEmpty(top)) top = "carpeta"; // una unidad entera, como "D:\"
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList(); }
                    catch (Exception ex) { Log.Error("No se pudo leer la carpeta " + path, ex); continue; }
                    foreach (var f in files)
                    {
                        var rel = f.Substring(path.Length).TrimStart('\\', '/').Replace(Path.DirectorySeparatorChar, '/');
                        Add(offer, f, top + "/" + rel, ref n);
                    }
                }
            }
            if (offer.Files.Count == 0) return null;
            lock (_lock)
            {
                Cleanup();
                _offers[offer.Id] = offer;
            }
            return offer;
        }

        private static void Add(Offer offer, string path, string name, ref int n)
        {
            if (offer.Files.Count >= MaxFiles) return;
            long size;
            try { size = new FileInfo(path).Length; }
            catch { return; }
            offer.Files.Add(new OfferFile { Id = "f" + (n++), Name = name, LocalPath = path, Size = size, Token = NewToken() });
        }

        /// <summary>Busca un archivo ofrecido; null si no existe, venció o la clave no coincide.</summary>
        public OfferFile Find(string offerId, string fileId, string token)
        {
            if (string.IsNullOrEmpty(offerId) || string.IsNullOrEmpty(fileId) || string.IsNullOrEmpty(token)) return null;
            lock (_lock)
            {
                Cleanup();
                Offer offer;
                if (!_offers.TryGetValue(offerId, out offer)) return null;
                var file = offer.Files.FirstOrDefault(f => f.Id == fileId);
                if (file == null || !SameText(file.Token, token)) return null;
                return file;
            }
        }

        public void Remove(string offerId)
        {
            lock (_lock) _offers.Remove(offerId ?? "");
        }

        private void Cleanup()
        {
            var now = DateTime.UtcNow;
            foreach (var id in _offers.Where(o => o.Value.Expires < now).Select(o => o.Key).ToList()) _offers.Remove(id);
        }

        /// <summary>Compara en tiempo constante.</summary>
        private static bool SameText(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static string NewToken()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
    }
}
