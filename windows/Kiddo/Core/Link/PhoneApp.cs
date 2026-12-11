using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kiddo.Core.Transfer;

namespace Kiddo.Core.Link
{
    internal enum AppStatus
    {
        Unknown,
        /// <summary>No hay kiddo.apk junto a kiddo.exe.</summary>
        NoApk,
        NotInstalled,
        Outdated,
        /// <summary>Instalada y al día; falta emparejar (o el PC perdió el emparejamiento).</summary>
        NeedsPairing,
        Ready,
    }

    /// <summary>
    /// Instala la app kiddo en el teléfono y la empareja con este PC, todo por adb
    /// (ver protocol/PROTOCOL.md, sección 1). No hace falta tocar nada en el teléfono.
    /// </summary>
    internal static class PhoneApp
    {
        public const string Package = "com.kiddo.app";

        public static string ApkPath
        {
            get
            {
                var dir = AppDomain.CurrentDomain.BaseDirectory;
                var path = Path.Combine(dir, "kiddo.apk");
                return File.Exists(path) ? path : null;
            }
        }

        /// <summary>La app del teléfono se publica con el mismo número de versión que la del PC.</summary>
        public static string BundledVersion
        {
            get
            {
                var v = typeof(PhoneApp).Assembly.GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public static string InstalledVersion(string serial)
        {
            var r = Adb.Shell(serial, "dumpsys package " + Package + " | grep versionName", 10000);
            var m = Regex.Match(r.Output, @"versionName=(\S+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        public static AppStatus Check(string serial, bool hasToken)
        {
            if (ApkPath == null) return AppStatus.NoApk;
            var installed = InstalledVersion(serial);
            if (installed == null) return AppStatus.NotInstalled;
            if (installed != BundledVersion) return AppStatus.Outdated;
            return hasToken ? AppStatus.Ready : AppStatus.NeedsPairing;
        }

        /// <summary>Instala (o actualiza) y empareja. Devuelve null si salió bien, o un mensaje de error.</summary>
        public static string InstallAndPair(string serial, string pcFingerprint, int linkPort, int sendPort, Action<string> saveTokenHash)
        {
            var apk = ApkPath;
            if (apk == null) return "Falta kiddo.apk junto a kiddo.exe. Descarga kiddo de nuevo.";

            if (InstalledVersion(serial) != BundledVersion)
            {
                var r = Adb.Run(180000, "-s", serial, "install", "-r", "-g", apk);
                var text = r.AllText;
                if (text.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE") || text.Contains("signatures do not match"))
                {
                    // Versión firmada con otra llave: se reinstala (solo se pierde el emparejamiento, que se rehace abajo).
                    Adb.Run(30000, "-s", serial, "uninstall", Package);
                    r = Adb.Run(180000, "-s", serial, "install", "-r", "-g", apk);
                    text = r.AllText;
                }
                if (!text.Contains("Success"))
                {
                    Log.Error("adb install: " + text);
                    return "No se pudo instalar la app en el teléfono.";
                }
                Log.Info("App kiddo " + BundledVersion + " instalada en el teléfono");
            }

            // Token nuevo. Solo se guarda en el PC cuando el teléfono confirma que lo recibió:
            // si la entrega falla, el emparejamiento anterior sigue valiendo.
            var tokenBytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(tokenBytes);
            var token = BitConverter.ToString(tokenBytes).Replace("-", "").ToLowerInvariant();

            // IPs del PC, primero las de la misma red que el teléfono (así no pierde tiempo
            // probando adaptadores virtuales como Hyper-V, WSL o VPN).
            var phoneIp = PhoneIp(serial);
            var hosts = string.Join(",", LocalSendDiscovery.LocalIPv4Addresses()
                .Select(a => a.ToString())
                .OrderByDescending(ip => SharedPrefix(ip, phoneIp)));
            Log.Info("Emparejar: IP del teléfono " + (phoneIp ?? "?") + ", IPs del PC " + hosts);

            var q = (Func<string, string>)PhoneSender.ShellQuote;
            var extras = " --es pc " + q(Environment.MachineName) +
                         " --es hosts " + q(hosts) +
                         " --ei port " + linkPort +
                         " --ei sendPort " + sendPort +
                         " --es fp " + q(pcFingerprint) +
                         " --es token " + q(token);

            // 1) Pantalla invisible de emparejamiento: Android la abre al instante.
            var start = Adb.Shell(serial, "am start -W -n " + Package + "/.PairActivity" + extras, 20000);
            var answer = start.AllText.Replace("\r", " ").Replace("\n", " ");
            Log.Info("Emparejar (pantalla): " + answer);
            bool delivered = answer.Contains("Status: ok") || answer.Contains("Complete");

            // 2) Apps de versiones anteriores (sin esa pantalla): broadcast en la cola rápida.
            //    0x10000020 = FLAG_RECEIVER_FOREGROUND | FLAG_INCLUDE_STOPPED_PACKAGES.
            if (!delivered)
            {
                var pair = Adb.Shell(serial, "am broadcast -f 0x10000020 -a " + Package + ".PAIR -n " + Package + "/.PairReceiver" + extras, 20000);
                answer = pair.AllText.Replace("\r", " ").Replace("\n", " ");
                Log.Info("Emparejar (broadcast): " + answer);
                delivered = answer.Contains("result=1");
            }
            if (!delivered) return "El teléfono no recibió los datos de emparejamiento. Abre la app kiddo en el teléfono e intenta de nuevo.";

            saveTokenHash(HashToken(token));
            Log.Info("App del teléfono emparejada");
            return null;
        }

        /// <summary>Le avisa a la app del teléfono (en pausa) que kiddo se abrió en el PC.</summary>
        public static void Wake(string serial, int sdk)
        {
            if (sdk >= 31)
            {
                // Android 12+ no deja que un aviso en segundo plano arranque la conexión:
                // se usa la pantalla invisible (como al emparejar), que sí puede.
                Adb.Shell(serial, "am start -n " + Package + "/.PairActivity --ez wake true", 10000);
                return;
            }
            Adb.Shell(serial, "am broadcast -f 0x10000020 -a " + Package + ".WAKE -n " + Package + "/.PairReceiver", 10000);
        }

        private static string PhoneIp(string serial)
        {
            int colon = serial.LastIndexOf(':');
            System.Net.IPAddress parsed;
            if (colon > 0 && System.Net.IPAddress.TryParse(serial.Substring(0, colon), out parsed)) return parsed.ToString();
            try { return Adb.GetWifiIp(serial); } catch { return null; }
        }

        /// <summary>Cuántos números iniciales comparten dos IPs (3 = misma red de casa).</summary>
        private static int SharedPrefix(string a, string b)
        {
            if (a == null || b == null) return 0;
            var x = a.Split('.');
            var y = b.Split('.');
            int n = 0;
            while (n < 4 && n < x.Length && n < y.Length && x[n] == y[n]) n++;
            return n;
        }

        public static string HashToken(string token)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(token ?? ""))).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// ¿El token vale? Se acepta el actual y, mientras el teléfono recibe el nuevo, también el
        /// anterior (así cambiar de token nunca deja al teléfono desconectado).
        /// </summary>
        public static bool TokenValid(string token, Settings settings)
        {
            if (TokenMatches(token, settings.LinkTokenHash))
            {
                if (!string.IsNullOrEmpty(settings.PreviousLinkTokenHash))
                {
                    settings.PreviousLinkTokenHash = "";
                    settings.Save();
                }
                return true;
            }
            return TokenMatches(token, settings.PreviousLinkTokenHash);
        }

        /// <summary>Compara en tiempo constante (para no filtrar pistas del token).</summary>
        public static bool TokenMatches(string token, string storedHash)
        {
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(storedHash)) return false;
            var a = HashToken(token);
            if (a.Length != storedHash.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ storedHash[i];
            return diff == 0;
        }
    }
}
