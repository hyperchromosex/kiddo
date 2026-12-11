using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Kiddo.Core
{
    /// <summary>
    /// Abre la pantalla del teléfono usando scrcpy (herramienta libre, Apache 2.0).
    /// kiddo solo la lanza con buenas opciones y la vigila.
    /// </summary>
    internal sealed class ScreenMirror : IDisposable
    {
        private readonly Settings _settings;
        private readonly SynchronizationContext _ui;
        private readonly object _lock = new object();
        private readonly Queue<string> _lastLines = new Queue<string>();
        private Process _process;
        private DateTime _startedAt;
        /// <summary>kiddo cerró la pantalla a propósito (Desconectar, actualizar, salir): no es un error.</summary>
        private volatile bool _closingOnPurpose;

        /// <summary>Se dispara (en el hilo de la interfaz) si la pantalla se cierra con un error.</summary>
        public event Action<string> Failed;
        /// <summary>Se dispara cuando la ventana de pantalla se abre o se cierra.</summary>
        public event Action RunningChanged;

        public ScreenMirror(Settings settings, SynchronizationContext ui)
        {
            _settings = settings;
            _ui = ui;
        }

        public bool IsRunning
        {
            get
            {
                lock (_lock) return _process != null && !_process.HasExited;
            }
        }

        public void Show(PhoneSnapshot phone)
        {
            if (IsRunning)
            {
                BringToFront();
                return;
            }
            if (!phone.Connected || string.IsNullOrEmpty(phone.Serial)) return;

            var args = new List<string>
            {
                "--serial", phone.Serial,
                "--window-title", "kiddo · " + (string.IsNullOrEmpty(phone.DeviceName) ? "teléfono" : phone.DeviceName),
                "--max-size", _settings.ScreenMaxSize.ToString(),
                "--video-bit-rate", (phone.SerialIsWifi ? _settings.WifiBitRateMbps : _settings.UsbBitRateMbps) + "M",
                "--max-fps", "60",
                "--stay-awake",
            };
            // El sonido del teléfono en el PC solo existe desde Android 11 (SDK 30).
            if (phone.Sdk > 0 && phone.Sdk < 30) args.Add("--no-audio");
            if (_settings.TurnScreenOff) args.Add("--turn-screen-off");

            var psi = new ProcessStartInfo(AppPaths.ScrcpyExe, ProcessRunner.JoinArgs(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppPaths.ToolsDir,
            };
            // Que scrcpy use el mismo adb que kiddo (así comparten la conexión Wi‑Fi).
            psi.EnvironmentVariables["ADB"] = AppPaths.AdbExe;

            try
            {
                var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.OutputDataReceived += (s, e) => Remember(e.Data);
                p.ErrorDataReceived += (s, e) => Remember(e.Data);
                p.Exited += OnExited;

                lock (_lock)
                {
                    _lastLines.Clear();
                    _process = p;
                    _closingOnPurpose = false;
                    _startedAt = DateTime.UtcNow;
                }
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                Log.Info("Pantalla abierta: " + psi.Arguments);
                RaiseRunningChanged();
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo abrir scrcpy", ex);
                lock (_lock) _process = null;
                RaiseFailed("No se pudo abrir la pantalla: " + ex.Message);
            }
        }

        public void Close()
        {
            Process p;
            lock (_lock) p = _process;
            if (p == null) return;
            _closingOnPurpose = true;
            try
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1500)) p.Kill();
                }
            }
            catch { }
        }

        private void BringToFront()
        {
            Process p;
            lock (_lock) p = _process;
            if (p == null) return;
            try
            {
                p.Refresh();
                var hwnd = p.MainWindowHandle;
                if (hwnd == IntPtr.Zero) return;
                if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
                Native.SetForegroundWindow(hwnd);
            }
            catch { }
        }

        private void Remember(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (_lock)
            {
                _lastLines.Enqueue(line.Trim());
                while (_lastLines.Count > 30) _lastLines.Dequeue();
            }
        }

        private void OnExited(object sender, EventArgs e)
        {
            var p = (Process)sender;
            int code;
            TimeSpan alive;
            string error = null;
            try { code = p.ExitCode; } catch { code = 0; }

            // Dar un instante para que lleguen las últimas líneas de texto.
            Thread.Sleep(200);

            lock (_lock)
            {
                alive = DateTime.UtcNow - _startedAt;
                if (code != 0)
                {
                    foreach (var line in _lastLines)
                        if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) error = line;
                    Log.Error("scrcpy terminó con código " + code + ": " + string.Join(" | ", _lastLines));
                }
                if (ReferenceEquals(_process, p)) _process = null;
            }
            try { p.Dispose(); } catch { }

            RaiseRunningChanged();
            if (code != 0 && !_closingOnPurpose) RaiseFailed(FriendlyError(error, alive));
        }

        private static string FriendlyError(string raw, TimeSpan alive)
        {
            var text = (raw ?? "").ToLowerInvariant();
            if (text.Contains("device disconnected") || alive.TotalSeconds > 10)
                return "Se perdió la conexión con el teléfono.";
            if (text.Contains("could not find") || text.Contains("not found"))
                return "No encuentro el teléfono. Revisa que siga conectado.";
            if (text.Contains("unauthorized"))
                return "Toca “Permitir” en el aviso de tu teléfono y vuelve a intentar.";
            return "No se pudo mostrar la pantalla." + (raw == null ? "" : " (" + raw + ")");
        }

        private void RaiseFailed(string message)
        {
            var h = Failed;
            if (h != null) _ui.Post(_ => h(message), null);
        }

        private void RaiseRunningChanged()
        {
            var h = RunningChanged;
            if (h != null) _ui.Post(_ => h(), null);
        }

        public void Dispose()
        {
            Close();
        }
    }
}
