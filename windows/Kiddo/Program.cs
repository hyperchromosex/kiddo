using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo
{
    internal static class Program
    {
        private const string MutexName = "Local\\kiddo-single-instance";

        [STAThread]
        private static void Main(string[] args)
        {
            var toSend = ParseSendArgs(args);
            bool updated = Array.IndexOf(args, "--updated") >= 0;

            // Tras actualizarse, esperar a que la versión anterior termine de cerrarse.
            int waitIdx = Array.IndexOf(args, "--wait-pid");
            int oldPid;
            if (waitIdx >= 0 && waitIdx + 1 < args.Length && int.TryParse(args[waitIdx + 1], out oldPid))
            {
                try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(20000); } catch { }
            }
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // kiddo ya está abierto: le pasamos el pedido y salimos.
                    var lines = new List<string>();
                    foreach (var f in toSend) lines.Add("send\t" + f);
                    if (lines.Count == 0) lines.Add("show");
                    InstanceChannel.Send(lines.ToArray());
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log.Error("Error en la interfaz", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    Log.Error("Error inesperado: " + e.ExceptionObject);

                Log.Info("kiddo iniciado" + (updated ? " (recién actualizado)" : ""));
                Updater.CleanupOldFiles();

                var app = new KiddoApp(toSend, updated);
                using (var channel = new InstanceChannel((cmd, arg) => app.HandleCommand(cmd, arg)))
                {
                    channel.Start();
                    Application.Run(app);
                }

                Log.Info("kiddo cerrado");
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>"kiddo.exe --send archivo1 archivo2…" (lo usa el clic derecho del Explorador).</summary>
        private static List<string> ParseSendArgs(string[] args)
        {
            var files = new List<string>();
            bool sending = false;
            foreach (var a in args)
            {
                if (a == "--send") { sending = true; continue; }
                if (sending && (File.Exists(a) || Directory.Exists(a))) files.Add(Path.GetFullPath(a));
            }
            return files;
        }
    }
}
