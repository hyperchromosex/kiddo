using System;
using System.Threading;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo
{
    internal static class Program
    {
        private const string MutexName = "Local\\kiddo-single-instance";
        private const string ShowEventName = "Local\\kiddo-show-panel";

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // kiddo ya está abierto: le pedimos que muestre su panel y salimos.
                    try
                    {
                        using (var show = EventWaitHandle.OpenExisting(ShowEventName)) show.Set();
                    }
                    catch { }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log.Error("Error en la interfaz", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    Log.Error("Error inesperado: " + e.ExceptionObject);

                Log.Info("kiddo iniciado");

                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                {
                    var app = new KiddoApp();
                    var ui = SynchronizationContext.Current;

                    var listener = new Thread(() =>
                    {
                        while (true)
                        {
                            try { showEvent.WaitOne(); }
                            catch { return; }
                            if (ui != null) ui.Post(_ => app.BringToFront(), null);
                        }
                    }) { IsBackground = true, Name = "kiddo-show-listener" };
                    listener.Start();

                    Application.Run(app);
                }

                Log.Info("kiddo cerrado");
                GC.KeepAlive(mutex);
            }
        }
    }
}
