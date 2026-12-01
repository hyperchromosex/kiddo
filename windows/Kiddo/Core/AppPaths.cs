using System;
using System.IO;

namespace Kiddo.Core
{
    /// <summary>Dónde vive cada cosa: configuración, registro y herramientas (adb, scrcpy).</summary>
    internal static class AppPaths
    {
        public static readonly string DataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kiddo");

        public static readonly string SettingsFile = Path.Combine(DataDir, "settings.ini");
        public static readonly string LogFile = Path.Combine(DataDir, "kiddo.log");

        private static string _toolsDir;

        /// <summary>
        /// Carpeta con adb.exe y scrcpy.exe. Se busca junto al .exe y, mientras
        /// se desarrolla, subiendo carpetas hasta encontrar windows\tools.
        /// </summary>
        public static string ToolsDir
        {
            get
            {
                if (_toolsDir != null) return _toolsDir;
                var dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 6 && dir != null; i++)
                {
                    var candidate = Path.Combine(dir, "tools");
                    if (File.Exists(Path.Combine(candidate, "adb.exe")))
                        return _toolsDir = candidate;
                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
                }
                return null;
            }
        }

        public static string AdbExe => ToolsDir == null ? null : Path.Combine(ToolsDir, "adb.exe");
        public static string ScrcpyExe => ToolsDir == null ? null : Path.Combine(ToolsDir, "scrcpy.exe");

        public static bool ToolsPresent =>
            ToolsDir != null && File.Exists(AdbExe) && File.Exists(ScrcpyExe);

        public static void EnsureDataDir()
        {
            try { Directory.CreateDirectory(DataDir); } catch { }
        }
    }
}
