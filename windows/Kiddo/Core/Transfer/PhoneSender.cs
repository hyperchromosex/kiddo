using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kiddo.Core.Transfer
{
    /// <summary>
    /// Envía archivos del PC al teléfono por la misma conexión de la pantalla (adb),
    /// así no hace falta ninguna app extra en el teléfono.
    /// Quedan en la carpeta Download/kiddo del teléfono y las fotos y videos aparecen en la galería.
    /// </summary>
    internal static class PhoneSender
    {
        public const string PhoneFolder = "/sdcard/Download/kiddo";

        private static readonly HashSet<string> MediaExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp",
            ".mp4", ".mkv", ".mov", ".webm", ".3gp", ".avi",
            ".mp3", ".m4a", ".aac", ".ogg", ".wav", ".flac", ".opus",
        };

        public sealed class Result
        {
            public int Sent;
            public List<string> Failed = new List<string>();
            /// <summary>Rutas en el teléfono de los archivos enviados (para avisarle a la app).</summary>
            public List<string> PhonePaths = new List<string>();
        }

        public static Result Send(string serial, IList<string> paths)
        {
            var result = new Result();
            Adb.Shell(serial, "mkdir -p " + ShellQuote(PhoneFolder));

            foreach (var raw in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = raw.TrimEnd('\\');
                if (path.EndsWith(":")) path += "\\"; // una unidad entera ("D:\")
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) { result.Failed.Add(path); continue; }

                // Tiempo máximo según el tamaño (mínimo 2 minutos, ~2 MB/s en el peor caso).
                long bytes = isDir ? FolderSize(path) : new FileInfo(path).Length;
                int timeout = (int)Math.Min(int.MaxValue, Math.Max(120000L, bytes / 2000L));

                // Si ya hay algo con ese nombre en el teléfono, usar "nombre (1)" en vez de pisarlo.
                var baseName = Path.GetFileName(path.TrimEnd('\\'));
                if (string.IsNullOrEmpty(baseName)) baseName = "carpeta";
                var name = UniqueRemoteName(serial, baseName, isDir);
                var r = Adb.Run(timeout, "-s", serial, "push", path, PhoneFolder + "/" + name);
                if (!r.Ok)
                {
                    Log.Error("adb push falló (" + path + "): " + r.AllText);
                    result.Failed.Add(path);
                    continue;
                }
                result.Sent++;

                // Avisar a la galería de las fotos, videos y música nuevos.
                var files = isDir
                    ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                        .Select(f => PhoneFolder + "/" + name + "/" + f.Substring(path.TrimEnd('\\').Length).TrimStart('\\').Replace('\\', '/'))
                    : new[] { PhoneFolder + "/" + name };
                result.PhonePaths.AddRange(files.Take(500));
                foreach (var remote in files.Where(f => MediaExtensions.Contains(Path.GetExtension(f))).Take(200))
                {
                    Adb.Shell(serial, "am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d " +
                        ShellQuote("file://" + EscapePath(remote)), 5000);
                }
            }
            return result;
        }

        private static string UniqueRemoteName(string serial, string name, bool isDir)
        {
            var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            var ext = isDir ? "" : Path.GetExtension(name);
            for (int i = 0; i < 50; i++)
            {
                var candidate = i == 0 ? name : stem + " (" + i + ")" + ext;
                var r = Adb.Shell(serial, "[ -e " + ShellQuote(PhoneFolder + "/" + candidate) + " ] && echo existe", 5000);
                if (!r.Output.Contains("existe")) return candidate;
            }
            return stem + " (" + DateTime.Now.ToString("HHmmss") + ")" + ext;
        }

        private static long FolderSize(string dir)
        {
            try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
            catch { return 0; }
        }

        private static string EscapePath(string path) =>
            string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

        /// <summary>Comillas simples para el intérprete del teléfono (sh).</summary>
        public static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";
    }
}
