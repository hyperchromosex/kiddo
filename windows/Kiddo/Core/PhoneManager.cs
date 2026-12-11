using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;

namespace Kiddo.Core
{
    internal enum PhoneState
    {
        /// <summary>Faltan adb.exe / scrcpy.exe junto a kiddo.exe.</summary>
        NoTools,
        Disconnected,
        /// <summary>El teléfono está por cable pero falta tocar "Permitir" en él.</summary>
        Unauthorized,
        Usb,
        Wifi,
    }

    /// <summary>Foto del estado actual, para pintar el panel y el ícono.</summary>
    internal sealed class PhoneSnapshot
    {
        public PhoneState State;
        public string DeviceName = "";
        public string Message = "";
        public bool MessageIsError;
        public bool Busy;
        /// <summary>Serial con el que se abre la pantalla (Wi‑Fi si hay, si no el cable).</summary>
        public string Serial;
        public bool SerialIsWifi;
        public int Sdk;
        public bool CanEnableWifi;

        public bool Connected => State == PhoneState.Usb || State == PhoneState.Wifi;
    }

    /// <summary>
    /// El cerebro de la conexión: sabe si el teléfono está por cable o por Wi‑Fi,
    /// activa el modo inalámbrico y se reconecta solo a la última IP conocida.
    /// </summary>
    internal sealed class PhoneManager : IDisposable
    {
        private const int ReconnectEveryMs = 10000;

        private readonly Settings _settings;
        private readonly SynchronizationContext _ui;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _lock = new object();
        private readonly Dictionary<string, DeviceInfo> _info = new Dictionary<string, DeviceInfo>();

        private List<AdbDevice> _devices = new List<AdbDevice>();
        private Thread _trackThread;
        private Timer _reconnectTimer;
        private int _reconnecting;
        private volatile bool _busy;
        private string _message = "";
        private bool _messageIsError;
        private PhoneState _lastState = PhoneState.Disconnected;
        private volatile bool _wifiSuspended;

        public event Action<PhoneSnapshot> Changed;

        public PhoneSnapshot Current { get; private set; }

        private sealed class DeviceInfo
        {
            public string Model = "";
            public int Sdk;
        }

        public PhoneManager(Settings settings, SynchronizationContext ui)
        {
            _settings = settings;
            _ui = ui;
            Current = new PhoneSnapshot { State = PhoneState.Disconnected, DeviceName = settings.LastDeviceName };
        }

        public void Start()
        {
            if (!AppPaths.ToolsPresent)
            {
                Log.Error("No se encontraron adb.exe / scrcpy.exe");
                Publish(new PhoneSnapshot
                {
                    State = PhoneState.NoTools,
                    Message = "Faltan las herramientas de pantalla (carpeta tools). Descarga kiddo de nuevo.",
                    MessageIsError = true,
                });
                return;
            }

            _trackThread = new Thread(TrackLoop) { IsBackground = true, Name = "kiddo-adb-track" };
            _trackThread.Start();
            _reconnectTimer = new Timer(_ => ReconnectTick(), null, 1500, ReconnectEveryMs);
        }

        // ------------------------------------------------------------------ acciones

        /// <summary>Pasa el teléfono (conectado por cable) a modo Wi‑Fi.</summary>
        public void EnableWifi()
        {
            var usb = UsbSerial();
            if (usb == null || _busy) return;

            RunBusy("Activando Wi‑Fi…", () =>
            {
                var ip = Adb.GetWifiIp(usb);
                if (ip == null)
                {
                    SetMessage("El teléfono y el PC no están en la misma red. Conéctalos al mismo Wi‑Fi, o comparte los datos del teléfono con el PC.", true);
                    return;
                }

                var r = Adb.Run(10000, "-s", usb, "tcpip", Adb.WifiPort.ToString());
                if (!r.Ok) Log.Error("adb tcpip: " + r.AllText);
                Thread.Sleep(2000);

                bool ok = false;
                for (int i = 0; i < 6 && !ok && !_cts.IsCancellationRequested; i++)
                {
                    ok = Adb.Connect(ip);
                    if (!ok) Thread.Sleep(1000);
                }

                if (ok)
                {
                    _settings.LastIp = ip;
                    _settings.Save();
                    Log.Info("Wi‑Fi activado en " + ip);
                    SetMessage("Listo. Ya puedes desconectar el cable.", false);
                }
                else
                {
                    SetMessage("No se pudo conectar por Wi‑Fi. Revisa que el PC y el teléfono estén en la misma red.", true);
                }
            });
        }

        /// <summary>Conecta a mano a una IP (por si el teléfono cambió de IP).</summary>
        public void ConnectToIp(string text)
        {
            IPAddress addr;
            var ip = (text ?? "").Trim();
            int colon = ip.IndexOf(':');
            if (colon > 0) ip = ip.Substring(0, colon);
            if (!IPAddress.TryParse(ip, out addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                SetMessage("Esa IP no es válida. Debe verse así: 192.168.1.25", true);
                Refresh();
                return;
            }

            RunBusy("Conectando a " + ip + "…", () =>
            {
                if (Adb.Connect(ip, 8000))
                {
                    _settings.LastIp = ip;
                    _settings.Save();
                    SetMessage("", false);
                }
                else
                {
                    SetMessage("No encontré el teléfono en " + ip + ". Si lo reiniciaste, conéctalo por cable una vez.", true);
                }
            });
        }

        /// <summary>
        /// "Desconectar" desde el teléfono: suelta la conexión por Wi‑Fi y no la reintenta
        /// hasta que la app del teléfono vuelva (Buscar mi PC) o se abra kiddo de nuevo.
        /// </summary>
        public void SuspendWifi()
        {
            _wifiSuspended = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> wifi;
                lock (_lock) wifi = _devices.Where(d => d.IsWifi).Select(d => d.Serial).ToList();
                if (!string.IsNullOrEmpty(_settings.LastIp)) wifi.Add(_settings.LastIp + ":" + Adb.WifiPort);
                foreach (var target in wifi.Distinct()) Adb.Disconnect(target);
                Log.Info("Desconectado a pedido del teléfono");
                Refresh();
            });
        }

        public void ResumeWifi()
        {
            if (!_wifiSuspended) return;
            _wifiSuspended = false;
            ThreadPool.QueueUserWorkItem(_ => ReconnectTick());
        }

        public void ShowMessage(string text, bool isError)
        {
            SetMessage(text, isError);
            Refresh();
        }

        // ------------------------------------------------------------------ seguimiento

        private void TrackLoop()
        {
            var token = _cts.Token;
            int failures = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Adb.TrackDevices(OnDevicesChanged, token);
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    failures++;
                    if (failures == 1 || failures % 10 == 0) Log.Info("Conexión con adb perdida: " + ex.Message);
                    OnDevicesChanged(new List<AdbDevice>());
                    Adb.StartServer();
                    token.WaitHandle.WaitOne(Math.Min(1000 * failures, 5000));
                    continue;
                }
                failures = 0;
            }
        }

        private void OnDevicesChanged(List<AdbDevice> devices)
        {
            lock (_lock) _devices = devices;

            // Datos del teléfono (modelo y versión de Android), una sola vez por serial.
            foreach (var d in devices.Where(x => x.IsReady))
            {
                bool known;
                lock (_lock) known = _info.ContainsKey(d.Serial);
                if (known) continue;

                var info = new DeviceInfo { Model = Adb.GetProp(d.Serial, "ro.product.model") };
                int sdk;
                if (int.TryParse(Adb.GetProp(d.Serial, "ro.build.version.sdk"), out sdk)) info.Sdk = sdk;
                lock (_lock) _info[d.Serial] = info;
            }

            Refresh();
        }

        private void ReconnectTick()
        {
            if (_cts.IsCancellationRequested || _busy || _wifiSuspended) return;
            var ip = _settings.LastIp;
            if (string.IsNullOrEmpty(ip)) return;
            if (Current.State == PhoneState.Wifi) return;
            if (Interlocked.Exchange(ref _reconnecting, 1) == 1) return;

            try
            {
                var target = ip + ":" + Adb.WifiPort;
                bool stale;
                lock (_lock) stale = _devices.Any(d => d.Serial == target && !d.IsReady);
                if (stale) Adb.Disconnect(target);
                Adb.Connect(ip, 4000);
            }
            catch (Exception ex)
            {
                Log.Error("Reconexión", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _reconnecting, 0);
            }
        }

        // ------------------------------------------------------------------ estado

        private string UsbSerial()
        {
            lock (_lock) return _devices.Where(d => d.IsReady && !d.IsWifi).Select(d => d.Serial).FirstOrDefault();
        }

        private readonly object _refreshLock = new object();

        private void Refresh()
        {
            lock (_refreshLock) RefreshCore();
        }

        private void RefreshCore()
        {
            var snap = new PhoneSnapshot();
            List<AdbDevice> devices;
            lock (_lock) devices = _devices;

            var wifi = devices.FirstOrDefault(d => d.IsReady && d.IsWifi);
            var usb = devices.FirstOrDefault(d => d.IsReady && !d.IsWifi);
            var pending = devices.FirstOrDefault(d => d.State == "unauthorized");
            var chosen = wifi ?? usb;

            if (chosen != null)
            {
                snap.State = wifi != null ? PhoneState.Wifi : PhoneState.Usb;
                snap.Serial = chosen.Serial;
                snap.SerialIsWifi = wifi != null;
                DeviceInfo info;
                lock (_lock) _info.TryGetValue(chosen.Serial, out info);
                if (info != null)
                {
                    snap.DeviceName = info.Model;
                    snap.Sdk = info.Sdk;
                }
                snap.CanEnableWifi = wifi == null && usb != null;
            }
            else if (pending != null)
            {
                snap.State = PhoneState.Unauthorized;
            }
            else
            {
                snap.State = PhoneState.Disconnected;
            }

            if (string.IsNullOrEmpty(snap.DeviceName)) snap.DeviceName = _settings.LastDeviceName;
            if (snap.Connected && !string.IsNullOrEmpty(snap.DeviceName) && snap.DeviceName != _settings.LastDeviceName)
            {
                _settings.LastDeviceName = snap.DeviceName;
                _settings.Save();
            }

            // Si llegó por Wi‑Fi a una IP nueva, la recordamos.
            if (wifi != null)
            {
                int colon = wifi.Serial.LastIndexOf(':');
                if (colon > 0)
                {
                    var ip = wifi.Serial.Substring(0, colon);
                    IPAddress parsed;
                    if (IPAddress.TryParse(ip, out parsed) && ip != _settings.LastIp)
                    {
                        _settings.LastIp = ip;
                        _settings.Save();
                    }
                }
            }

            // Un mensaje viejo se borra cuando el estado cambia (salvo durante una acción).
            if (snap.State != _lastState && !_busy) SetMessage("", false);
            _lastState = snap.State;

            snap.Busy = _busy;
            snap.Message = _message;
            snap.MessageIsError = _messageIsError;
            if (snap.Message.Length == 0) snap.Message = DefaultHint(snap);

            Publish(snap);
        }

        private string DefaultHint(PhoneSnapshot s)
        {
            switch (s.State)
            {
                case PhoneState.Disconnected:
                    if (_wifiSuspended) return "Desconectaste desde el teléfono. Para volver, toca “Buscar mi PC” en la app del teléfono.";
                    return string.IsNullOrEmpty(_settings.LastIp)
                        ? "Conecta tu teléfono con el cable USB para empezar."
                        : "Buscando tu teléfono en el Wi‑Fi… Si lo reiniciaste, conéctalo por cable una vez.";
                case PhoneState.Unauthorized:
                    return "Mira tu teléfono y toca “Permitir” en el aviso de depuración USB.";
                case PhoneState.Usb:
                    return "Conectado por cable. Toca “Activar Wi‑Fi” para usarlo sin cable.";
                default:
                    return "";
            }
        }

        private void SetMessage(string text, bool isError)
        {
            _message = text ?? "";
            _messageIsError = isError && _message.Length > 0;
        }

        private void RunBusy(string busyText, Action work)
        {
            if (_busy) return;
            _busy = true;
            SetMessage(busyText, false);
            Refresh();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { work(); }
                catch (Exception ex)
                {
                    Log.Error(busyText, ex);
                    SetMessage("Algo salió mal. Intenta de nuevo.", true);
                }
                finally
                {
                    _busy = false;
                    Refresh();
                }
            });
        }

        private void Publish(PhoneSnapshot snap)
        {
            Current = snap;
            var handler = Changed;
            if (handler == null) return;
            _ui.Post(_ => handler(snap), null);
        }

        public void Dispose()
        {
            _cts.Cancel();
            if (_reconnectTimer != null) _reconnectTimer.Dispose();
            if (_trackThread != null) _trackThread.Join(1000);
        }
    }
}
