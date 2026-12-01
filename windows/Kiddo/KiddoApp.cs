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

            _phone.Changed += OnPhoneChanged;
            _mirror.RunningChanged += () => OnPhoneChanged(_phone.Current);
            _mirror.Failed += msg => _phone.ShowMessage(msg, true);

            OnPhoneChanged(_phone.Current);
            _phone.Start();

            // Al abrir kiddo se muestra el panel una vez, para que sepas dónde vive.
            _panel.ShowPanel();
        }

        /// <summary>Lo llama Program cuando alguien abre kiddo otra vez estando ya abierto.</summary>
        public void BringToFront()
        {
            _panel.ShowPanel();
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
