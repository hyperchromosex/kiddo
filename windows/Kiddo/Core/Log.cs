using System;
using System.IO;

namespace Kiddo.Core
{
    /// <summary>Registro sencillo en %APPDATA%\kiddo\kiddo.log para diagnosticar problemas.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private const long MaxBytes = 512 * 1024;

        public static void Info(string message) => Write("INFO", message);
        public static void Error(string message) => Write("ERROR", message);
        public static void Error(string message, Exception ex) => Write("ERROR", message + ": " + ex.Message);

        private static void Write(string level, string message)
        {
            lock (Gate)
            {
                try
                {
                    AppPaths.EnsureDataDir();
                    var file = new FileInfo(AppPaths.LogFile);
                    if (file.Exists && file.Length > MaxBytes)
                    {
                        var old = AppPaths.LogFile + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(AppPaths.LogFile, old);
                    }
                    File.AppendAllText(AppPaths.LogFile,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + level + " " + message + Environment.NewLine);
                }
                catch
                {
                    // El registro nunca debe tumbar la app.
                }
            }
        }
    }
}
