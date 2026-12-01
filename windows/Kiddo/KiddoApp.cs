using System;
using System.Threading;
using System.Windows.Forms;
using Kiddo.Core;
using Kiddo.UI;

namespace Kiddo
{
    /// <summary>
    /// La app completa: ícono junto al reloj + panel + conexión + pantalla.
    /// No tiene ventana principal; vive en la bandeja hasta que tocas "Salir".
    /// </summary>
    internal sealed class KiddoApp : ApplicationContext
    {
        private readonly Settings _settings;
        private readonly PanelForm _panel;
        private readonly NotifyIcon _tray;
        private readonly TrayIcons _icons;
        private readonly PhoneManager _phone;
        private readonly ScreenMirror _mirror;
        private readonly ToolStripMenuItem _menuScreen;
        private bool _exiting;
        private System.Windows.Forms.Timer _pinTimer;
        private int _pinAttempts;

        public KiddoApp()
        {
            _settings = Settings.Load();

            _panel = new PanelForm();
            _panel.CreateControl(); // crea el hilo de interfaz y su SynchronizationContext
            var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            _phone = new PhoneManager(_settings, ui);
            _mirror = new ScreenMirror(_settings, ui);
            _icons = new TrayIcons();

            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
            menu.Items.Add("Abrir kiddo", null, (s, e) => _panel.ShowPanel());
            _menuScreen = new ToolStripMenuItem("Ver pantalla", null, (s, e) => OpenScreen());
            menu.Items.Add(_menuScreen);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Salir", null, (s, e) => Exit());

            _tray = new NotifyIcon
            {
                Icon = _icons.Disconnected,
                Text = "kiddo",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) _panel.Toggle();
            };

            _panel.ScreenClicked += OpenScreen;
            _panel.EnableWifiClicked += () => _phone.EnableWifi();
            _panel.ConnectIpClicked += ip => _phone.ConnectToIp(ip);
            _panel.ExitClicked += Exit;
            _panel.PinClicked += PinNow;

            _phone.Changed += OnPhoneChanged;
            _mirror.RunningChanged += () => OnPhoneChanged(_phone.Current);
            _mirror.Failed += msg => _phone.ShowMessage(msg, true);

            OnPhoneChanged(_phone.Current);
            _phone.Start();

            // Al abrir kiddo se muestra el panel una vez, para que sepas dónde vive.
            _panel.ShowPanel();

            // La primera vez, sacar el ícono de los "íconos ocultos" y dejarlo junto al reloj.
            if (!_settings.TrayPinned)
            {
                _pinTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                _pinTimer.Tick += (s, e) => AutoPinTick();
                _pinTimer.Start();
            }
        }

        /// <summary>Lo llama Program cuando alguien abre kiddo otra vez estando ya abierto.</summary>
        public void BringToFront()
        {
            _panel.ShowPanel();
        }

        private void AutoPinTick()
        {
            _pinAttempts++;
            var result = TrayPin.TryPin();
            if (result == TrayPin.Result.Pinned)
            {
                _settings.TrayPinned = true;
                _settings.Save();
                RefreshTrayIcon();
            }
            // Windows tarda unos segundos en registrar el ícono nuevo: se intenta hasta ~30 s.
            if (result != TrayPin.Result.NotFoundYet || _pinAttempts >= 15)
            {
                _pinTimer.Stop();
                _pinTimer.Dispose();
                _pinTimer = null;
            }
        }

        private void PinNow()
        {
            if (TrayPin.TryPin() == TrayPin.Result.Pinned)
            {
                _settings.TrayPinned = true;
                _settings.Save();
                RefreshTrayIcon();
                _phone.ShowMessage("Listo. El ícono de kiddo queda junto al reloj.", false);
            }
            else
            {
                TrayPin.OpenTaskbarSettings();
                _phone.ShowMessage("En la ventana que se abrió, busca “Otros íconos de la bandeja del sistema” y activa kiddo.", false);
            }
        }

        /// <summary>Quita y vuelve a poner el ícono para que Windows aplique el cambio al momento.</summary>
        private void RefreshTrayIcon()
        {
            _tray.Visible = false;
            _tray.Visible = true;
        }

        private void OnPhoneChanged(PhoneSnapshot snap)
        {
            if (_exiting) return;
            _panel.UpdateState(snap, _mirror.IsRunning);

            switch (snap.State)
            {
                case PhoneState.Wifi:
                case PhoneState.Usb:
                    _tray.Icon = _icons.Connected;
                    break;
                case PhoneState.Unauthorized:
                    _tray.Icon = _icons.Waiting;
                    break;
                default:
                    _tray.Icon = _icons.Disconnected;
                    break;
            }

            string text;
            switch (snap.State)
            {
                case PhoneState.Wifi: text = "kiddo · conectado por Wi‑Fi"; break;
                case PhoneState.Usb: text = "kiddo · conectado por cable"; break;
                case PhoneState.Unauthorized: text = "kiddo · esperando permiso"; break;
                default: text = "kiddo · desconectado"; break;
            }
            _tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;

            _menuScreen.Enabled = snap.Connected;
            _menuScreen.Text = _mirror.IsRunning ? "Mostrar pantalla" : "Ver pantalla";
        }

        private void OpenScreen()
        {
            var snap = _phone.Current;
            if (!snap.Connected)
            {
                _phone.ShowMessage("Primero conecta el teléfono.", true);
                _panel.ShowPanel();
                return;
            }
            _panel.HidePanel();
            _mirror.Show(snap);
        }

        private void Exit()
        {
            if (_exiting) return;
            _exiting = true;
            _tray.Visible = false;
            _panel.Hide();
            if (_pinTimer != null) _pinTimer.Dispose();

            _mirror.Dispose();
            _phone.Dispose();
            // Cerrar el servidor de adb para no dejar nada corriendo en segundo plano.
            // El teléfono sigue en modo Wi‑Fi: la próxima vez kiddo se reconecta solo.
            if (AppPaths.ToolsPresent)
            {
                var t = new Thread(() => Adb.KillServer()) { IsBackground = true };
                t.Start();
                t.Join(3000);
            }

            _tray.Dispose();
            _icons.Dispose();
            _panel.Dispose();
            ExitThread();
        }
    }
}
