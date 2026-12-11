using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using Kiddo.Core.Transfer;

namespace Kiddo.Core
{
    internal sealed class UpdateInfo
    {
        public Version Version;
        public string Tag = "";
        public string ZipUrl = "";
        public long Size;
        /// <summary>Huella SHA‑256 que publica GitHub para el archivo (si la da).</summary>
        public string Sha256;
    }

    /// <summary>
    /// Busca versiones nuevas de kiddo en GitHub (Releases), las descarga y se reemplaza a sí mismo.
    /// Windows no deja borrar un programa abierto, pero sí renombrarlo: kiddo.exe pasa a
    /// kiddo.exe.old, se copia el nuevo y se reinicia. Los .old se borran en el siguiente arranque.
    /// </summary>
    internal static class Updater
    {
        private const string Repo = "hyperchromosex/kiddo";
        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

        public static Version Current => typeof(Updater).Assembly.GetName().Version;

        /// <summary>Devuelve la versión nueva disponible, o null si no hay (o no se pudo revisar).</summary>
        public static UpdateInfo Check()
        {
            try
            {
                return Parse(Get("https://api.github.com/repos/" + Repo + "/releases/latest"), Current);
            }
            catch (WebException ex)
            {
                // 404 = repositorio privado (o sin versiones publicadas). No es un error para el usuario.
                Log.Info("Buscar actualización: " + ex.Message);
            }
            catch (Exception ex)
            {
                Log.Error("Buscar actualización", ex);
            }
            return null;
        }

        /// <summary>Lee la respuesta de GitHub y devuelve la versión si es más nueva que "current".</summary>
        public static UpdateInfo Parse(string json, Version cur)
        {
            {
                var release = Json.Read(json);
                var tag = Json.Str(release, "tag_name") ?? "";
                Version v;
                if (!Version.TryParse(tag.TrimStart('v'), out v)) return null;
                if (new Version(v.Major, v.Minor, Math.Max(0, v.Build)) <= new Version(cur.Major, cur.Minor, Math.Max(0, cur.Build))) return null;

                object assetsObj;
                release.TryGetValue("assets", out assetsObj);
                var assets = assetsObj as object[] ?? (assetsObj as System.Collections.ArrayList)?.ToArray() ?? new object[0];
                foreach (var a in assets.OfType<System.Collections.Generic.Dictionary<string, object>>())
                {
                    var name = Json.Str(a, "name") ?? "";
                    if (!name.EndsWith("-windows.zip", StringComparison.OrdinalIgnoreCase)) continue;
                    var digest = Json.Str(a, "digest") ?? "";
                    return new UpdateInfo
                    {
                        Version = v,
                        Tag = tag,
                        ZipUrl = Json.Str(a, "browser_download_url"),
                        Size = Json.Long(a, "size"),
                        Sha256 = digest.StartsWith("sha256:") ? digest.Substring(7) : null,
                    };
                }
            }
            return null;
        }

        /// <summary>
        /// Descarga y deja listos los archivos nuevos. Devuelve la carpeta con kiddo.exe nuevo.
        /// </summary>
        public static string Download(UpdateInfo info)
        {
            var work = Path.Combine(Path.GetTempPath(), "kiddo-update");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "kiddo.zip");

            var req = (HttpWebRequest)WebRequest.Create(info.ZipUrl);
            req.UserAgent = "kiddo-updater";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            using (var resp = req.GetResponse())
            using (var input = resp.GetResponseStream())
            using (var output = File.Create(zip))
            {
                input.CopyTo(output);
            }

            if (!string.IsNullOrEmpty(info.Sha256))
            {
                string actual;
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(zip))
                    actual = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
                if (!actual.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La descarga no coincide con la huella publicada; se canceló por seguridad.");
            }

            var extracted = Path.Combine(work, "files");
            ZipFile.ExtractToDirectory(zip, extracted);
            var exe = Directory.GetFiles(extracted, "kiddo.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) throw new InvalidDataException("El paquete no trae kiddo.exe.");
            return Path.GetDirectoryName(exe);
        }

        /// <summary>
        /// Reemplaza los archivos de kiddo por los nuevos y abre la versión nueva
        /// (que espera a que esta se cierre). Después, la app actual debe salir.
        /// </summary>
        public static void InstallAndRestart(string newDir)
        {
            // Cada archivo viejo se aparta como .old (Windows deja renombrar aunque esté en uso).
            // Si algo falla a mitad, se devuelven todos y kiddo queda como estaba.
            var moved = new System.Collections.Generic.List<string>();
            var copied = new System.Collections.Generic.List<string>();
            try
            {
                foreach (var src in Directory.GetFiles(newDir, "*", SearchOption.AllDirectories))
                {
                    var rel = src.Substring(newDir.Length).TrimStart('\\');
                    var dst = Path.Combine(AppDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (File.Exists(dst))
                    {
                        var old = dst + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(dst, old);
                        moved.Add(dst);
                    }
                    File.Copy(src, dst);
                    copied.Add(dst);
                }
            }
            catch
            {
                foreach (var dst in copied) { try { File.Delete(dst); } catch { } }
                foreach (var dst in moved)
                {
                    try
                    {
                        if (File.Exists(dst)) File.Delete(dst); // copia a medias
                        File.Move(dst + ".old", dst);
                    }
                    catch { }
                }
                throw;
            }

            Restart();
            Log.Info("Actualización instalada; reiniciando");
        }

        /// <summary>Abre kiddo de nuevo (espera a que esta copia se cierre). Después, la app actual debe salir.</summary>
        public static void Restart(bool updated = true)
        {
            var me = Process.GetCurrentProcess().Id;
            Process.Start(new ProcessStartInfo(Path.Combine(AppDir, "kiddo.exe"), (updated ? "--updated " : "") + "--wait-pid " + me)
            {
                UseShellExecute = false,
                WorkingDirectory = AppDir,
            });
        }

        /// <summary>Borra restos de una actualización anterior.</summary>
        public static void CleanupOldFiles()
        {
            try
            {
                foreach (var f in Directory.GetFiles(AppDir, "*.old", SearchOption.AllDirectories))
                {
                    try { File.Delete(f); } catch { }
                }
                var work = Path.Combine(Path.GetTempPath(), "kiddo-update");
                if (Directory.Exists(work)) Directory.Delete(work, true);
            }
            catch { }
        }

        private static string Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "kiddo-updater";
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;
            using (var resp = req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream()))
                return reader.ReadToEnd();
        }
    }
}
