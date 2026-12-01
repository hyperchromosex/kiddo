using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Kiddo.Core
{
    /// <summary>
    /// Saca el ícono de kiddo de la flechita de "íconos ocultos" y lo deja junto al reloj.
    ///
    /// Windows 11 guarda esa preferencia por programa en
    /// HKCU\Control Panel\NotifyIconSettings\(número)\IsPromoted.
    /// Es lo mismo que hace el interruptor de Configuración › Barra de tareas,
    /// y solo se toca la entrada de kiddo.
    /// </summary>
    internal static class TrayPin
    {
        private const string RootKey = @"Control Panel\NotifyIconSettings";

        public enum Result
        {
            /// <summary>Quedó fijado (o ya lo estaba).</summary>
            Pinned,
            /// <summary>Windows todavía no registró el ícono de kiddo (pasa la primera vez, unos segundos).</summary>
            NotFoundYet,
            /// <summary>Esta versión de Windows no usa ese registro (por ejemplo Windows 10).</summary>
            NotSupported,
        }

        public static Result TryPin()
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(RootKey))
                {
                    if (root == null) return Result.NotSupported;

                    var exe = Process.GetCurrentProcess().MainModule.FileName;
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using (var key = root.OpenSubKey(name, writable: true))
                        {
                            if (key == null) continue;
                            var stored = key.GetValue("ExecutablePath") as string;
                            if (!SamePath(stored, exe)) continue;

                            var current = key.GetValue("IsPromoted");
                            if (!(current is int) || (int)current != 1)
                            {
                                key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                                Log.Info("Ícono fijado junto al reloj");
                            }
                            return Result.Pinned;
                        }
                    }
                }
                return Result.NotFoundYet;
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo fijar el ícono", ex);
                return Result.NotSupported;
            }
        }

        /// <summary>Abre Configuración › Personalización › Barra de tareas.</summary>
        public static void OpenTaskbarSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("No se pudo abrir Configuración", ex); }
        }

        /// <summary>
        /// Windows a veces guarda la ruta con una carpeta conocida al inicio, como
        /// "{F38BF404-...}\kiddo\kiddo.exe". Se compara el final de la ruta.
        /// </summary>
        private static bool SamePath(string stored, string exe)
        {
            if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(exe)) return false;
            if (string.Equals(stored, exe, StringComparison.OrdinalIgnoreCase)) return true;

            if (stored.StartsWith("{"))
            {
                int close = stored.IndexOf('}');
                if (close > 0)
                {
                    var rest = stored.Substring(close + 1);
                    return rest.Length > 1 && exe.EndsWith(rest, StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }
    }
}
