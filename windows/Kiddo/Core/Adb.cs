using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kiddo.Core
{
    internal sealed class AdbDevice
    {
        public string Serial;
        /// <summary>"device" (listo), "unauthorized" (falta aceptar en el teléfono) u "offline".</summary>
        public string State;

        /// <summary>Conectado por red: "192.168.1.5:5555" o, en Android 11+, "adb-XXXX._adb-tls-connect._tcp".</summary>
        public bool IsWifi => Serial.Contains(":") || Serial.Contains("._adb-tls");
        public bool IsReady => State == "device";
    }

    /// <summary>Habla con adb.exe (el puente oficial de Android) que viene dentro de scrcpy.</summary>
    internal static class Adb
    {
        public const int WifiPort = 5555;
        private const int ServerPort = 5037;

        public static ProcessResult Run(int timeoutMs, params string[] args)
        {
            return ProcessRunner.Run(AppPaths.AdbExe, args, timeoutMs);
        }

        public static ProcessResult Shell(string serial, string command, int timeoutMs = 8000)
        {
            return Run(timeoutMs, "-s", serial, "shell", command);
        }

        public static bool StartServer()
        {
            var r = ProcessRunner.Run(AppPaths.AdbExe, new[] { "start-server" }, 20000, captureOutput: false);
            if (!r.Ok) Log.Error("adb start-server falló (código " + r.ExitCode + ")" + (r.TimedOut ? " por tiempo" : ""));
            return r.Ok;
        }

        public static void KillServer()
        {
            ProcessRunner.Run(AppPaths.AdbExe, new[] { "kill-server" }, 5000, captureOutput: false);
        }

        public static string GetProp(string serial, string prop)
        {
            var r = Shell(serial, "getprop " + prop);
            return r.Ok ? r.Output.Trim() : "";
        }

        /// <summary>IP del teléfono en la red Wi‑Fi, o null si no está en Wi‑Fi.</summary>
        public static string GetWifiIp(string serial)
        {
            var r = Shell(serial, "ip -f inet addr show wlan0");
            var m = Regex.Match(r.Output, @"inet\s+(\d+\.\d+\.\d+\.\d+)");
            if (m.Success) return m.Groups[1].Value;

            r = Shell(serial, "ip route");
            m = Regex.Match(r.Output, @"wlan\d+.*?src\s+(\d+\.\d+\.\d+\.\d+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Intenta "adb connect ip:5555". Devuelve true si quedó conectado.</summary>
        public static bool Connect(string ip, int timeoutMs = 5000)
        {
            var r = Run(timeoutMs, "connect", ip + ":" + WifiPort);
            var text = r.AllText.ToLowerInvariant();
            return !r.TimedOut && text.Contains("connected to") && !text.Contains("cannot") && !text.Contains("failed");
        }

        public static void Disconnect(string target)
        {
            Run(4000, "disconnect", target);
        }

        /// <summary>
        /// Escucha al servidor de adb y avisa cada vez que cambia la lista de teléfonos.
        /// Es instantáneo y casi no consume nada (no pregunta cada X segundos).
        /// Bloquea hasta que se cancele o se caiga la conexión con el servidor.
        /// </summary>
        public static void TrackDevices(Action<List<AdbDevice>> onChange, CancellationToken cancel)
        {
            using (var client = new TcpClient())
            {
                Native.NoInherit(client.Client);
                client.Connect("127.0.0.1", ServerPort);
                using (cancel.Register(() => { try { client.Close(); } catch { } }))
                {
                    var stream = client.GetStream();
                    var request = "host:track-devices";
                    var bytes = Encoding.ASCII.GetBytes(request.Length.ToString("x4") + request);
                    stream.Write(bytes, 0, bytes.Length);

                    var status = Encoding.ASCII.GetString(ReadExactly(stream, 4));
                    if (status != "OKAY") throw new InvalidOperationException("adb respondió " + status);

                    while (!cancel.IsCancellationRequested)
                    {
                        int len = Convert.ToInt32(Encoding.ASCII.GetString(ReadExactly(stream, 4)), 16);
                        var payload = len > 0 ? Encoding.UTF8.GetString(ReadExactly(stream, len)) : "";
                        onChange(ParseDevices(payload));
                    }
                }
            }
        }

        public static List<AdbDevice> ParseDevices(string text)
        {
            var list = new List<AdbDevice>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                list.Add(new AdbDevice { Serial = parts[0], State = parts[1] });
            }
            return list;
        }

        private static byte[] ReadExactly(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                read += n;
            }
            return buffer;
        }
    }
}
