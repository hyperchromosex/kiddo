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

            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) { result.Failed.Add(path); continue; }

                // Tiempo máximo según el tamaño (mínimo 2 minutos, ~2 MB/s en el peor caso).
                long bytes = isDir ? FolderSize(path) : new FileInfo(path).Length;
                int timeout = (int)Math.Min(int.MaxValue, Math.Max(120000L, bytes / 2000L));

                var r = Adb.Run(timeout, "-s", serial, "push", path, PhoneFolder + "/");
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
                        .Select(f => PhoneFolder + "/" + Path.GetFileName(path) + "/" + f.Substring(path.TrimEnd('\\').Length + 1).Replace('\\', '/'))
                    : new[] { PhoneFolder + "/" + Path.GetFileName(path) };
                result.PhonePaths.AddRange(files.Take(500));
                foreach (var remote in files.Where(f => MediaExtensions.Contains(Path.GetExtension(f))).Take(200))
                {
                    Adb.Shell(serial, "am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d " +
                        ShellQuote("file://" + EscapePath(remote)), 5000);
                }
            }
            return result;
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
