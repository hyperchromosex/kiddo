using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Kiddo.Core;
using Kiddo.Core.Link;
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

        // App kiddo del teléfono
        private LinkServer _link;
        private ClipboardWatcher _clip;
        private bool _appLinked;
        private AppStatus _appStatus = AppStatus.Unknown;
        private string _appCheckedSerial;
        private bool _appBusy;
        private bool _appErrorShown;
        private DateTime _lastAutoPair = DateTime.MinValue;

        /// <summary>Envíos por la app que esperan su respuesta ("ya los descargué").</summary>
        private sealed class OfferWait
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public int Ok, Failed;
            public string Error;
        }
        private readonly Dictionary<string, OfferWait> _offerWaits = new Dictionary<string, OfferWait>();

        private readonly bool _justUpdated;
        private UpdateInfo _update;
        private bool _updating;
        private System.Windows.Forms.Timer _updateTimer;
        private DateTime _lastUpdateCheck = DateTime.MinValue;

        public KiddoApp(IList<string> initialSend, bool justUpdated = false)
        {
            _justUpdated = justUpdated;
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

            // Portapapeles: lo que copias en el PC va a la app del teléfono (si está conectada).
            _clip = new ClipboardWatcher();
            _clip.TextCopied += text =>
            {
                var link = _link;
                if (link != null && link.IsConnected) ThreadPool.QueueUserWorkItem(_ => link.SendClip(text));
            };
            _panel.AppButtonClicked += InstallPhoneApp;
            _panel.UpdateClicked += InstallUpdate;
            // Al abrir el panel, revisar si hay versión nueva (máximo cada 10 minutos).
            _panel.Opened += () =>
            {
                if ((DateTime.UtcNow - _lastUpdateCheck).TotalMinutes >= 10) CheckForUpdate();
            };

            // Buscar versiones nuevas: a los 5 s de abrir y luego cada 6 horas.
            _updateTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _updateTimer.Tick += (s, e) => { _updateTimer.Interval = 6 * 60 * 60 * 1000; CheckForUpdate(); };
            _updateTimer.Start();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                _transfer.LoadIdentity();
                _transfer.Start();
                if (_transfer.Error != null) _ui.Post(__ => _phone.ShowMessage(_transfer.Error, true), null);
                StartLink();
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

        // ------------------------------------------------------------ app del teléfono

        private void StartLink()
        {
            try
            {
                var link = new LinkServer(_transfer.Certificate, _transfer.Fingerprint,
                    token => PhoneApp.TokenValid(token, _settings));
                link.Connected += name => _ui.Post(_ =>
                {
                    _appLinked = true;
                    _phone.ResumeWifi(); // si se había desconectado desde el teléfono, volver a conectar la pantalla
                    // Si quedó un aviso de "no logró conectarse", ya no aplica.
                    if (_appErrorShown) { _appErrorShown = false; _phone.ShowMessage("", false); }
                    RefreshAppUi();
                }, null);
                link.Disconnected += () => _ui.Post(_ => { _appLinked = false; RefreshAppUi(); }, null);
                link.ClipReceived += text => _ui.Post(_ => { if (!_exiting) _clip.SetFromPhone(text); }, null);
                // La app del teléfono tiene un token viejo: volver a emparejar solo (por adb, que es seguro).
                link.Denied += () => _ui.Post(_ => OnLinkDenied(), null);
                link.OfferDone += (id, ok, failed, error) =>
                {
                    OfferWait w;
                    lock (_offerWaits) _offerWaits.TryGetValue(id, out w);
                    if (w == null) return;
                    w.Ok = ok;
                    w.Failed = failed;
                    w.Error = error;
                    w.Done.Set();
                };
                link.DisconnectRequested += () => _ui.Post(_ =>
                {
                    if (_exiting) return;
                    _mirror.Close();
                    _phone.SuspendWifi();
                }, null);
                TransferService.StartWithRetry(() => link.Start());
                _link = link;
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo iniciar el enlace con la app del teléfono", ex);
                _ui.Post(_ => _phone.ShowMessage(
                    "La conexión con la app del teléfono no arrancó (puerto 53318 ocupado). Cierra kiddo y vuelve a abrirlo.", true), null);
            }
        }

        private void OnLinkDenied()
        {
            if (_exiting || _appBusy || _appLinked) return;
            _appStatus = AppStatus.NeedsPairing;
            RefreshAppUi();
            if (!_phone.Current.Connected) return; // sin adb no se puede; queda el botón para cuando conecte
            if ((DateTime.UtcNow - _lastAutoPair).TotalMinutes < 2) return;
            _lastAutoPair = DateTime.UtcNow;
            Log.Info("La app del teléfono tiene un emparejamiento viejo: emparejando de nuevo");
            InstallPhoneApp();
        }

        /// <summary>Revisa (en segundo plano) si la app del teléfono está instalada y al día.</summary>
        private void CheckPhoneApp(PhoneSnapshot snap)
        {
            if (!snap.Connected || snap.Serial == _appCheckedSerial || _appBusy) return;
            _appCheckedSerial = snap.Serial;
            var serial = snap.Serial;
            var sdk = snap.Sdk;
            // Versiones anteriores no guardaban la huella: se asume la actual.
            if (string.IsNullOrEmpty(_settings.LinkFingerprint) && !string.IsNullOrEmpty(_settings.LinkTokenHash) &&
                !string.IsNullOrEmpty(_transfer.Fingerprint))
            {
                _settings.LinkFingerprint = _transfer.Fingerprint;
                _settings.Save();
            }
            // Si el PC cambió de identidad (certificado nuevo), la app del teléfono ya no lo reconoce: emparejar de nuevo.
            bool hasToken = !string.IsNullOrEmpty(_settings.LinkTokenHash) &&
                            string.Equals(_settings.LinkFingerprint, _transfer.Fingerprint, StringComparison.OrdinalIgnoreCase);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                AppStatus status;
                try
                {
                    status = PhoneApp.Check(serial, hasToken);
                    // Si la app del teléfono quedó en pausa al cerrar kiddo, despertarla (solo si no está conectada).
                    var l = _link;
                    bool linked = l != null && l.IsConnected;
                    if (!linked && (status == AppStatus.Ready || status == AppStatus.Outdated)) PhoneApp.Wake(serial, sdk);
                }
                catch (Exception ex) { Log.Error("Revisar app del teléfono", ex); status = AppStatus.Unknown; }
                _ui.Post(__ =>
                {
                    _appStatus = status;
                    RefreshAppUi();
                    // Recién actualizado el PC: actualizar también la app del teléfono, sin preguntar.
                    if (_justUpdated && status == AppStatus.Outdated && !_appBusy) InstallPhoneApp();
                }, null);
            });
        }

        private void RefreshAppUi()
        {
            if (_exiting) return;
            string button = null;
            if (_phone.Current.Connected && !_appBusy)
            {
                switch (_appStatus)
                {
                    // Actualizar se ofrece aunque la app vieja esté conectada.
                    case AppStatus.Outdated: button = "Actualizar app del teléfono"; break;
                    case AppStatus.NotInstalled: if (!_appLinked) button = "Instalar app kiddo en el teléfono"; break;
                    case AppStatus.NeedsPairing: if (!_appLinked) button = "Emparejar app del teléfono"; break;
                }
            }
            _panel.SetAppState(_appLinked, button);
        }

        private void InstallPhoneApp()
        {
            var snap = _phone.Current;
            if (!snap.Connected || _appBusy) return;
            if (_link == null)
            {
                _phone.ShowMessage("La conexión con la app del teléfono no arrancó. Cierra kiddo y vuelve a abrirlo.", true);
                return;
            }
            _appBusy = true;
            RefreshAppUi();
            _phone.ShowMessage(_appStatus == AppStatus.NeedsPairing ? "Emparejando…" : "Instalando la app en el teléfono…", false);

            var serial = snap.Serial;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error;
                try
                {
                    error = PhoneApp.InstallAndPair(serial, _transfer.Fingerprint, _link.Port, _transfer.Port, hash =>
                    {
                        // El token anterior sigue valiendo hasta que el teléfono se conecte con el nuevo.
                        if (!string.IsNullOrEmpty(_settings.LinkTokenHash) && _settings.LinkTokenHash != hash)
                            _settings.PreviousLinkTokenHash = _settings.LinkTokenHash;
                        _settings.LinkTokenHash = hash;
                        _settings.LinkFingerprint = _transfer.Fingerprint;
                        _settings.Save();
                    });
                }
                catch (Exception ex)
                {
                    Log.Error("Instalar app del teléfono", ex);
                    error = "Algo salió mal al instalar la app.";
                }
                // Confirmar de verdad: esperar a que la app se conecte con el token nuevo (hasta 60 s).
                if (error == null)
                {
                    bool linked = false;
                    for (int i = 0; i < 120 && !linked; i++)
                    {
                        Thread.Sleep(500);
                        var l = _link;
                        linked = l != null && l.IsConnected;
                    }
                    if (!linked)
                        error = "La app quedó instalada, pero no logró conectarse. Revisa que el teléfono y el PC estén en el mismo Wi‑Fi.";
                }
                _ui.Post(__ =>
                {
                    _appBusy = false;
                    _appStatus = error == null ? AppStatus.Ready : AppStatus.Unknown;
                    _appCheckedSerial = error == null ? serial : null;
                    // Si se conectó mientras tanto, no mostrar el error.
                    if (error != null && _appLinked) error = null;
                    _appErrorShown = error != null;
                    _phone.ShowMessage(error ?? "Listo. La app kiddo quedó instalada y conectada.", error != null);
                    RefreshAppUi();
                }, null);
            });
        }

        // ------------------------------------------------------------ actualizaciones

        private void CheckForUpdate()
        {
            if (_updating) return;
            _lastUpdateCheck = DateTime.UtcNow;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var info = Updater.Check();
                Log.Info("Buscar actualización: " + (info == null ? "no hay versión nueva" : "disponible " + info.Tag));
                _ui.Post(__ =>
                {
                    if (_exiting || _updating) return;
                    _update = info;
                    _panel.SetUpdate(info == null ? null : "Actualizar kiddo a " + info.Tag, false);
                }, null);
            });
        }

        private void InstallUpdate()
        {
            var info = _update;
            if (info == null || _updating) return;
            _updating = true;
            _panel.SetUpdate("Descargando " + info.Tag + "…", true);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                string newDir = null, error = null;
                try { newDir = Updater.Download(info); }
                catch (Exception ex)
                {
                    Log.Error("Descargar actualización", ex);
                    error = ex is System.IO.InvalidDataException ? ex.Message : "No se pudo descargar la actualización. Revisa tu internet.";
                }
                _ui.Post(__ =>
                {
                    if (error != null)
                    {
                        _updating = false;
                        _panel.SetUpdate("Actualizar kiddo a " + info.Tag, false);
                        _phone.ShowMessage(error, true);
                        return;
                    }
                    try
                    {
                        // Soltar los archivos en uso (pantalla y adb) antes de reemplazarlos.
                        // Primero dejar de vigilar adb (si no, lo vuelve a abrir), y después cerrarlo.
                        _mirror.Dispose();
                        _phone.Dispose();
                        if (_link != null) _link.Dispose();
                        _transfer.Dispose();
                        Adb.KillServer();
                        Updater.InstallAndRestart(newDir);
                        Exit();
                    }
                    catch (Exception ex)
                    {
                        // Los archivos ya se restauraron; como las conexiones se cerraron, abrir kiddo de nuevo.
                        Log.Error("Instalar actualización (se vuelve a la versión anterior)", ex);
                        Updater.Restart(false);
                        Exit();
                    }
                }, null);
            });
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

        /// <summary>¿Se puede enviar por la app kiddo? (no necesita el modo de depuración).</summary>
        private bool CanSendViaApp()
        {
            var link = _link;
            return link != null && link.IsConnected && link.SupportsOffers && _transfer.Running;
        }

        private sealed class SendOutcome
        {
            public int Total, Failed;
            public string Error;
        }

        private void SendQueued()
        {
            if (_sending || _sendQueue.Count == 0) return;
            var snap = _phone.Current;
            bool viaApp = CanSendViaApp();
            if (!viaApp && !snap.Connected && DateTime.UtcNow < _sendWaitUntil)
            {
                _sendTimer.Interval = 1000;
                _sendTimer.Start();
                return;
            }
            if (!viaApp && !snap.Connected)
            {
                _sendQueue.Clear();
                Notify("No se pudo enviar", "Tu teléfono no está conectado. Abre la app kiddo en el teléfono y vuelve a intentar.", () => _panel.ShowPanel());
                return;
            }

            var batch = _sendQueue.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _sendQueue.Clear();
            _sending = true;
            Notify("Enviando a tu teléfono", Describe(batch) + "…", null);

            var serial = snap.Serial;
            var link = _link;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                SendOutcome result;
                try { result = viaApp ? SendViaApp(link, batch) : SendViaAdb(serial, batch); }
                catch (Exception ex)
                {
                    Log.Error("Envío al teléfono", ex);
                    result = new SendOutcome { Total = batch.Count, Failed = batch.Count };
                }
                _ui.Post(__ =>
                {
                    _sending = false;
                    if (result.Failed == 0)
                        Notify("Enviado a tu teléfono", Describe(batch) + " · en Download/kiddo", null);
                    else if (!string.IsNullOrEmpty(result.Error))
                        Notify("No se pudo enviar todo", result.Error, null);
                    else
                        Notify("Algunos archivos no se enviaron",
                            result.Failed + " de " + result.Total + " fallaron. Revisa que el teléfono siga conectado.", null);
                    if (_sendQueue.Count > 0) SendQueued();
                }, null);
            });
        }

        /// <summary>Envío por la app kiddo: le ofrece los archivos y espera a que diga "listo".</summary>
        private SendOutcome SendViaApp(LinkServer link, IList<string> batch)
        {
            var offer = _transfer.Offers.Create(batch, TimeSpan.FromHours(3));
            if (offer == null) return new SendOutcome { Total = batch.Count, Failed = batch.Count, Error = "No encontré esos archivos en el PC." };
            int total = offer.Files.Count;
            Log.Info("Envío por la app: " + total + " archivo(s), " + (offer.TotalBytes / 1024) + " KB");

            var wait = new OfferWait();
            lock (_offerWaits) _offerWaits[offer.Id] = wait;
            try
            {
                if (!link.SendOffer(offer, _transfer.Port))
                    return new SendOutcome { Total = total, Failed = total, Error = "Se cortó la conexión con el teléfono." };

                // Paciencia según el tamaño (~0,5 MB/s en el peor caso); si la app se desconecta, se espera un rato.
                var deadline = DateTime.UtcNow.AddSeconds(60 + offer.TotalBytes / 500000);
                int offlineSeconds = 0;
                while (!wait.Done.Wait(1000))
                {
                    if (_exiting) return new SendOutcome { Total = total, Failed = total };
                    offlineSeconds = link.IsConnected ? 0 : offlineSeconds + 1;
                    if (offlineSeconds > 30 || DateTime.UtcNow > deadline)
                        return new SendOutcome { Total = total, Failed = total, Error = "El teléfono dejó de responder. Revisa que siga en el mismo Wi‑Fi." };
                }

                int failed = Math.Max(wait.Failed, total - wait.Ok);
                string error = null;
                if (failed > 0 && wait.Error == "permission")
                    error = "Abre la app kiddo en el teléfono y permite que guarde archivos.";
                else if (failed > 0 && wait.Error == "space")
                    error = "El teléfono no tiene espacio suficiente.";
                Log.Info("Envío por la app terminado: " + wait.Ok + " recibidos, " + failed + " fallaron" + (wait.Error != null ? " (" + wait.Error + ")" : ""));
                return new SendOutcome { Total = total, Failed = failed, Error = error };
            }
            finally
            {
                lock (_offerWaits) _offerWaits.Remove(offer.Id);
                _transfer.Offers.Remove(offer.Id);
            }
        }

        /// <summary>Envío por el modo de depuración (adb), para apps del teléfono anteriores a la 0.5.0.</summary>
        private SendOutcome SendViaAdb(string serial, IList<string> batch)
        {
            var result = PhoneSender.Send(serial, batch);
            var link = _link;
            if (link != null && link.IsConnected && result.PhonePaths.Count > 0) link.SendFiles(result.PhonePaths);
            return new SendOutcome { Total = batch.Count, Failed = result.Failed.Count };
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
                        "“" + sender.DisplayName + "” (" + sender.Ip + ") quiere enviarte " + what + " por LocalSend. " +
                        "Acepta solo si lo estás enviando tú.",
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
                _clip.SetFromPhone(text); // sin volver a mandarlo al teléfono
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
            if (!snap.Connected) _appCheckedSerial = null;
            else CheckPhoneApp(snap);
            RefreshAppUi();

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
            if (_updateTimer != null) _updateTimer.Dispose();

            // Avisar a la app del teléfono para que deje de buscar el PC.
            if (_link != null && _link.IsConnected)
            {
                var link = _link;
                var t = new Thread(() => link.SendBye()) { IsBackground = true };
                t.Start();
                t.Join(1500);
            }

            _mirror.Dispose();
            _phone.Dispose(); // antes de cerrar adb, para que no lo vuelva a abrir
            _sendTimer.Dispose();
            if (_link != null) _link.Dispose();
            _clip.Dispose();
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
