using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Kiddo.Core;
using Kiddo.Core.Transfer;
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

        private readonly SynchronizationContext _ui;
        private readonly TransferService _transfer;
        private readonly List<string> _sendQueue = new List<string>();
        private readonly System.Windows.Forms.Timer _sendTimer;
        private bool _sending;
        private DateTime _sendWaitUntil;
        private Action _balloonAction;

        public KiddoApp(IList<string> initialSend)
        {
            _settings = Settings.Load();

            _panel = new PanelForm();
            _panel.CreateControl(); // crea el hilo de interfaz y su SynchronizationContext
            var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _ui = ui;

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
            _tray.BalloonTipClicked += (s, e) => { var a = _balloonAction; _balloonAction = null; if (a != null) a(); };

            _panel.ScreenClicked += OpenScreen;
            _panel.EnableWifiClicked += () => _phone.EnableWifi();
            _panel.ConnectIpClicked += ip => _phone.ConnectToIp(ip);
            _panel.ExitClicked += Exit;
            _panel.PinClicked += PinNow;
            _panel.OpenFolderClicked += () => TransferService.OpenFolder(_settings.ReceiveFolder);
            _panel.ChangeFolderClicked += ChangeReceiveFolder;
            _panel.SetReceiveFolder(_settings.ReceiveFolder);

            // Archivos: PC → teléfono (clic derecho) y teléfono → PC (LocalSend).
            _sendTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _sendTimer.Tick += (s, e) => { _sendTimer.Stop(); SendQueued(); };
            try { ShellIntegration.Register(Application.ExecutablePath); }
            catch (Exception ex) { Log.Error("Menú del clic derecho", ex); }

            _transfer = new TransferService(_settings) { AskApproval = AskApprovalBlocking };
            _transfer.Received += (sender, files) => _ui.Post(_ => OnFilesReceived(sender, files), null);
            _transfer.TextReceived += (sender, text) => _ui.Post(_ => OnTextReceived(sender, text), null);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                _transfer.Start();
                if (_transfer.Error != null) _ui.Post(__ => _phone.ShowMessage(_transfer.Error, true), null);
            });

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

            // Si kiddo se abrió desde "Enviar a mi teléfono", enviar cuando el teléfono aparezca.
            if (initialSend != null && initialSend.Count > 0)
            {
                QueueSend(initialSend);
            }
        }

        /// <summary>Pedidos de otra copia de kiddo (abrir panel o enviar archivos). Llega en otro hilo.</summary>
        public void HandleCommand(string cmd, string arg)
        {
            _ui.Post(_ =>
            {
                if (_exiting) return;
                if (cmd == "show") _panel.ShowPanel();
                else if (cmd == "send" && arg.Length > 0) QueueSend(new[] { arg });
            }, null);
        }

        // ------------------------------------------------------------ PC → teléfono

        private void QueueSend(IEnumerable<string> paths)
        {
            _sendQueue.AddRange(paths);
            // Si el teléfono está reconectándose, esperar hasta 15 s antes de rendirse.
            _sendWaitUntil = DateTime.UtcNow.AddSeconds(15);
            // Windows abre una copia por archivo seleccionado: esperar un momento y juntarlos.
            _sendTimer.Interval = 700;
            _sendTimer.Stop();
            _sendTimer.Start();
        }

        private void SendQueued()
        {
            if (_sending || _sendQueue.Count == 0) return;
            var snap = _phone.Current;
            if (!snap.Connected && DateTime.UtcNow < _sendWaitUntil)
            {
                _sendTimer.Interval = 1000;
                _sendTimer.Start();
                return;
            }
            if (!snap.Connected)
            {
                _sendQueue.Clear();
                Notify("No se pudo enviar", "Tu teléfono no está conectado. Ábrelo en kiddo y vuelve a intentar.", () => _panel.ShowPanel());
                return;
            }

            var batch = _sendQueue.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _sendQueue.Clear();
            _sending = true;
            Notify("Enviando a tu teléfono", Describe(batch) + "…", null);

            var serial = snap.Serial;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                PhoneSender.Result result;
                try { result = PhoneSender.Send(serial, batch); }
                catch (Exception ex)
                {
                    Log.Error("Envío al teléfono", ex);
                    result = new PhoneSender.Result { Failed = batch };
                }
                _ui.Post(__ =>
                {
                    _sending = false;
                    if (result.Failed.Count == 0)
                        Notify("Enviado a tu teléfono", Describe(batch) + " · en Download/kiddo", null);
                    else
                        Notify("Algunos archivos no se enviaron",
                            result.Failed.Count + " de " + batch.Count + " fallaron. Revisa que el teléfono siga conectado.", null);
                    if (_sendQueue.Count > 0) SendQueued();
                }, null);
            });
        }

        private static string Describe(IList<string> paths)
        {
            if (paths.Count == 1) return Path.GetFileName(paths[0].TrimEnd('\\'));
            return paths.Count + " archivos";
        }

        // ------------------------------------------------------------ teléfono → PC

        /// <summary>Se llama desde el servidor (otro hilo) y espera hasta 60 s la respuesta del usuario.</summary>
        private bool AskApprovalBlocking(SenderInfo sender, int count)
        {
            bool answer = false;
            using (var done = new ManualResetEventSlim(false))
            {
                _ui.Post(_ =>
                {
                    var what = count == 1 ? "un archivo" : count + " archivos";
                    _panel.AskApproval(
                        "“" + sender.DisplayName + "” quiere enviarte " + what + ". " +
                        "Si aceptas, no se volverá a preguntar por este teléfono.",
                        ok => { answer = ok; try { done.Set(); } catch { } });
                    Notify("¿Recibir archivos?", "“" + sender.DisplayName + "” quiere enviarte " + what + ". Toca para responder.",
                        () => _panel.ShowPanel());
                }, null);

                if (!done.Wait(TimeSpan.FromSeconds(60)))
                    _ui.Post(_ => _panel.CancelApproval(), null);
            }
            return answer;
        }

        private void OnFilesReceived(SenderInfo sender, IList<string> files)
        {
            if (_exiting || files.Count == 0) return;
            var first = files[0];
            var text = files.Count == 1 ? Path.GetFileName(first) : files.Count + " archivos";
            Notify("Llegó de " + sender.DisplayName, text + " · toca para abrir", () => TransferService.OpenFolder(_settings.ReceiveFolder, first));
        }

        private void OnTextReceived(SenderInfo sender, string text)
        {
            if (_exiting || string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetText(text);
                Notify("Texto copiado", "Lo que mandó " + sender.DisplayName + " ya está en tu portapapeles.", null);
            }
            catch (Exception ex) { Log.Error("Portapapeles", ex); }
        }

        private void ChangeReceiveFolder()
        {
            _panel.HidePanel();
            using (var dialog = new FolderBrowserDialog
            {
                Description = "Elige dónde guardar los archivos que lleguen del teléfono",
                SelectedPath = _settings.ReceiveFolder,
                ShowNewFolderButton = true,
            })
            {
                if (dialog.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(dialog.SelectedPath))
                {
                    _settings.ReceiveFolder = dialog.SelectedPath;
                    _settings.Save();
                    _panel.SetReceiveFolder(dialog.SelectedPath);
                }
            }
            _panel.ShowPanel();
        }

        /// <summary>Aviso de Windows (abajo a la derecha). La acción se ejecuta si lo tocas.</summary>
        private void Notify(string title, string text, Action onClick)
        {
            if (_exiting) return;
            _balloonAction = onClick;
            _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.None);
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
            _sendTimer.Dispose();
            _transfer.Dispose();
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
