using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Kiddo.Core
{
    /// <summary>
    /// Preferencias guardadas en %APPDATA%\kiddo\settings.ini (formato clave=valor).
    /// </summary>
    internal sealed class Settings
    {
        /// <summary>Última IP conocida del teléfono, para reconectar solo.</summary>
        public string LastIp { get; set; } = "";

        /// <summary>Nombre del último teléfono conectado (ej. "moto g(8)").</summary>
        public string LastDeviceName { get; set; } = "";

        /// <summary>Lado más largo de la ventana de pantalla, en píxeles.</summary>
        public int ScreenMaxSize { get; set; } = 1024;

        /// <summary>Calidad del video por Wi‑Fi, en megabits por segundo.</summary>
        public int WifiBitRateMbps { get; set; } = 6;

        /// <summary>Calidad del video por cable, en megabits por segundo.</summary>
        public int UsbBitRateMbps { get; set; } = 8;

        /// <summary>Apagar la pantalla del teléfono mientras se ve en el PC.</summary>
        public bool TurnScreenOff { get; set; }

        /// <summary>Ya se sacó el ícono de los "íconos ocultos" una vez (no se repite si el usuario lo vuelve a esconder).</summary>
        public bool TrayPinned { get; set; }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(AppPaths.SettingsFile)) return s;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadAllLines(AppPaths.SettingsFile, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }

                string v;
                int n;
                if (map.TryGetValue("LastIp", out v)) s.LastIp = v;
                if (map.TryGetValue("LastDeviceName", out v)) s.LastDeviceName = v;
                if (map.TryGetValue("ScreenMaxSize", out v) && int.TryParse(v, out n) && n >= 320) s.ScreenMaxSize = n;
                if (map.TryGetValue("WifiBitRateMbps", out v) && int.TryParse(v, out n) && n > 0) s.WifiBitRateMbps = n;
                if (map.TryGetValue("UsbBitRateMbps", out v) && int.TryParse(v, out n) && n > 0) s.UsbBitRateMbps = n;
                if (map.TryGetValue("TurnScreenOff", out v)) s.TurnScreenOff = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                if (map.TryGetValue("TrayPinned", out v)) s.TrayPinned = v == "1";
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo leer la configuración", ex);
            }
            return s;
        }

        public void Save()
        {
            try
            {
                AppPaths.EnsureDataDir();
                var sb = new StringBuilder();
                sb.AppendLine("# Configuración de kiddo");
                sb.AppendLine("LastIp=" + LastIp);
                sb.AppendLine("LastDeviceName=" + LastDeviceName);
                sb.AppendLine("ScreenMaxSize=" + ScreenMaxSize);
                sb.AppendLine("WifiBitRateMbps=" + WifiBitRateMbps);
                sb.AppendLine("UsbBitRateMbps=" + UsbBitRateMbps);
                sb.AppendLine("TurnScreenOff=" + (TurnScreenOff ? "1" : "0"));
                sb.AppendLine("TrayPinned=" + (TrayPinned ? "1" : "0"));
                File.WriteAllText(AppPaths.SettingsFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo guardar la configuración", ex);
            }
        }
    }
}
