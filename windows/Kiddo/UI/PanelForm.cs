using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo.UI
{
    /// <summary>
    /// El panel pequeño que se abre al hacer clic en el ícono de kiddo junto al reloj.
    /// Se cierra solo al hacer clic en cualquier otra parte.
    /// </summary>
    internal sealed class PanelForm : Form
    {
        private const int DesignWidth = 320;

        private readonly Label _title = new Label();
        private readonly Label _version = new Label();
        private readonly DeviceCard _card = new DeviceCard();
        private readonly Label _message = new Label();
        private readonly KButton _screen = new KButton(KButtonKind.Primary) { Text = "Ver pantalla" };
        private readonly KButton _wifi = new KButton(KButtonKind.Secondary) { Text = "Activar Wi‑Fi" };
        private readonly KButton _appButton = new KButton(KButtonKind.Secondary);
        private readonly KButton _updateButton = new KButton(KButtonKind.Secondary);
        private string _updateText;
        private bool _updateBusy;
        private string _appButtonText;
        private readonly KButton _ipToggle = new KButton(KButtonKind.Link) { Text = "Conectar por IP", TextAlign = ContentAlignment.MiddleLeft };
        private readonly TextBox _ipBox = new TextBox();
        private readonly KButton _ipGo = new KButton(KButtonKind.Secondary) { Text = "Conectar" };
        private readonly Label _approval = new Label();
        private readonly KButton _approve = new KButton(KButtonKind.Primary) { Text = "Aceptar" };
        private readonly KButton _reject = new KButton(KButtonKind.Secondary) { Text = "Rechazar" };
        private readonly Label _filesLabel = new Label();
        private readonly KButton _openFolder = new KButton(KButtonKind.Link) { Text = "Abrir carpeta", TextAlign = ContentAlignment.MiddleLeft };
        private readonly KButton _changeFolder = new KButton(KButtonKind.Link) { Text = "Cambiar carpeta", TextAlign = ContentAlignment.MiddleRight };
        private readonly Label _help = new Label();
        private readonly KButton _helpLink = new KButton(KButtonKind.Link) { Text = "Ayuda", TextAlign = ContentAlignment.MiddleLeft };
        private readonly KButton _pinLink = new KButton(KButtonKind.Link) { Text = "Fijar ícono" };
        private readonly KButton _exitLink = new KButton(KButtonKind.Link) { Text = "Salir", TextAlign = ContentAlignment.MiddleRight };
        private readonly Bitmap _star;

        private PhoneSnapshot _snap = new PhoneSnapshot();
        private bool _screenOpen;
        private bool _showIp;
        private bool _showHelp;
        private DateTime _hiddenAt = DateTime.MinValue;
        private string _receiveFolder = "";
        private string _approvalText;
        private Action<bool> _approvalAnswer;
        private DateTime _approvalShownAt;

        public event Action ScreenClicked;
        public event Action EnableWifiClicked;
        public event Action<string> ConnectIpClicked;
        public event Action ExitClicked;
        public event Action PinClicked;
        public event Action OpenFolderClicked;
        public event Action AppButtonClicked;
        public event Action UpdateClicked;
        /// <summary>Se abrió el panel (para revisar actualizaciones, por ejemplo).</summary>
        public event Action Opened;
        public event Action ChangeFolderClicked;

        private const string HelpText =
            "La primera vez, prepara tu teléfono:\n" +
            "1. Ajustes › Acerca del teléfono: toca 7 veces “Número de compilación”.\n" +
            "2. Ajustes › Sistema › Opciones de desarrollador: activa “Depuración USB”.\n" +
            "3. Conecta el cable y toca “Permitir” en el teléfono.\n" +
            "4. Aquí toca “Activar Wi‑Fi” y desconecta el cable.\n\n" +
            "Los nombres cambian un poco según la marca del teléfono. " +
            "Si reinicias el teléfono, repite el paso 3 y 4.\n\n" +
            "Archivos:\n" +
            "• Al teléfono: clic derecho sobre un archivo › “Enviar a mi teléfono” " +
            "(en Windows 11 está en “Mostrar más opciones”). Llegan a Download/kiddo.\n" +
            "• Al PC: instala la app LocalSend en el teléfono, toca Compartir › LocalSend " +
            "y elige este PC. Llegan a la carpeta de abajo.\n\n" +
            "Si el ícono de kiddo se esconde en la flechita ^ junto al reloj, " +
            "toca “Fijar ícono” (abajo).";

        public PanelForm()
        {
            Text = "kiddo";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = Theme.Body();
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;

            _star = TrayIcons.LoadStar(new Size(Dpi.S(24), Dpi.S(24)));

            _title.Text = "kiddo";
            _title.Font = Theme.Title();
            _title.ForeColor = Theme.Text;
            _title.AutoSize = true;

            var v = typeof(PanelForm).Assembly.GetName().Version;
            _version.Text = "v" + v.Major + "." + v.Minor + (v.Build > 0 ? "." + v.Build : "");
            _version.Font = Theme.Small();
            _version.ForeColor = Theme.TextSecondary;
            _version.AutoSize = true;

            _message.Font = Theme.Body();
            _message.ForeColor = Theme.TextSecondary;
            _message.AutoSize = false;
            _message.Padding = Padding.Empty;
            _message.UseMnemonic = false;

            _approval.Font = Theme.Body();
            _approval.ForeColor = Theme.Text;
            _approval.AutoSize = false;
            _approval.Padding = Padding.Empty;
            _approval.UseMnemonic = false;
            _approve.Click += (s, e) => AnswerApproval(true);
            _reject.Click += (s, e) => AnswerApproval(false);

            _filesLabel.Font = Theme.Small();
            _filesLabel.ForeColor = Theme.TextSecondary;
            _filesLabel.AutoSize = false;
            _filesLabel.AutoEllipsis = true;
            _openFolder.Click += (s, e) => { var h = OpenFolderClicked; if (h != null) h(); };
            _changeFolder.Click += (s, e) => { var h = ChangeFolderClicked; if (h != null) h(); };

            _help.Text = HelpText;
            _help.Font = Theme.Small();
            _help.ForeColor = Theme.TextSecondary;
            _help.AutoSize = false;
            _help.Padding = Padding.Empty;
            _help.UseMnemonic = false;
            _help.Visible = false;

            _ipBox.BorderStyle = BorderStyle.FixedSingle;
            _ipBox.BackColor = Theme.Card;
            _ipBox.ForeColor = Theme.Text;
            _ipBox.Font = Theme.Body();
            _ipBox.Visible = false;
            _ipGo.Visible = false;
            _ipBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FireConnectIp(); }
            };

            _screen.Click += (s, e) => { var h = ScreenClicked; if (h != null) h(); };
            _wifi.Click += (s, e) => { var h = EnableWifiClicked; if (h != null) h(); };
            _ipGo.Click += (s, e) => FireConnectIp();
            _appButton.Click += (s, e) => { var h = AppButtonClicked; if (h != null) h(); };
            _updateButton.Click += (s, e) => { var h = UpdateClicked; if (h != null) h(); };
            _ipToggle.Click += (s, e) => { _showIp = !_showIp; Relayout(); if (_showIp) _ipBox.Focus(); };
            _helpLink.Click += (s, e) => { _showHelp = !_showHelp; Relayout(); };
            _exitLink.Click += (s, e) => { var h = ExitClicked; if (h != null) h(); };
            _pinLink.Click += (s, e) => { var h = PinClicked; if (h != null) h(); };

            Controls.AddRange(new Control[]
            {
                _title, _version, _card, _approval, _approve, _reject, _message, _screen, _wifi, _appButton, _updateButton, _ipToggle, _ipBox, _ipGo,
                _filesLabel, _openFolder, _changeFolder, _help, _helpLink, _pinLink, _exitLink,
            });

            Relayout();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_TOOLWINDOW = 0x80; // no aparece en Alt+Tab
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.ApplyWindows11Look(Handle, Theme.ToRgb(Theme.WindowBorder));
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            HidePanel();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) HidePanel();
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // Estrella de kiddo junto al título.
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(_star, Dpi.S(16), _title.Top + (_title.Height - _star.Height) / 2, _star.Width, _star.Height);
            // Línea fina sobre el pie del panel.
            int y = _helpLink.Top - Dpi.S(8);
            using (var pen = new Pen(Theme.Divider))
                e.Graphics.DrawLine(pen, Dpi.S(16), y, Width - Dpi.S(16), y);
            // Borde (en Windows 10, donde no hay borde de sistema).
            using (var pen = new Pen(Theme.WindowBorder))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        /// <summary>Abre o cierra el panel (clic en el ícono).</summary>
        public void Toggle()
        {
            // Al hacer clic en el ícono, el panel ya se escondió por perder el foco:
            // en ese caso el clic significa "cerrar", no "volver a abrir".
            if (Visible) { HidePanel(); return; }
            if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 300) return;
            ShowPanel();
        }

        public void ShowPanel()
        {
            Relayout();
            PlaceNearClock();
            Show();
            Activate();
            var h = Opened;
            if (h != null) h();
        }

        public void HidePanel()
        {
            if (!Visible) return;
            _hiddenAt = DateTime.UtcNow;
            _showHelp = false;
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _star != null) _star.Dispose();
            base.Dispose(disposing);
        }

        public void UpdateState(PhoneSnapshot snap, bool screenOpen)
        {
            _snap = snap;
            _screenOpen = screenOpen;
            if (snap.Connected) _showIp = false;
            Relayout();
            if (Visible) PlaceNearClock();
        }

        /// <summary>Botón de actualización de kiddo (null = no hay versión nueva).</summary>
        public void SetUpdate(string text, bool busy)
        {
            _updateText = text;
            _updateBusy = busy;
            Relayout();
        }

        /// <summary>Estado de la app kiddo del teléfono: conectada o no, y el botón a mostrar (o null).</summary>
        public void SetAppState(bool linked, string buttonText)
        {
            _card.AppLinked = linked;
            _appButtonText = buttonText;
            Relayout();
        }

        /// <summary>Muestra la carpeta donde se guardan los archivos recibidos.</summary>
        public void SetReceiveFolder(string folder)
        {
            _receiveFolder = folder ?? "";
            Relayout();
        }

        /// <summary>Pregunta en el panel si se aceptan archivos de un teléfono nuevo.</summary>
        public void AskApproval(string text, Action<bool> answer)
        {
            if (_approvalAnswer != null) _approvalAnswer(false);
            _approvalText = text;
            _approvalAnswer = answer;
            _approvalShownAt = DateTime.UtcNow;
            ShowPanel();
        }

        /// <summary>Se acabó el tiempo para responder (el teléfono dejó de esperar).</summary>
        public void CancelApproval()
        {
            _approvalAnswer = null;
            _approvalText = null;
            Relayout();
        }

        private void AnswerApproval(bool ok)
        {
            // El panel aparece solo: un clic que ya venía en camino no debe aceptar sin querer.
            if (ok && (DateTime.UtcNow - _approvalShownAt).TotalMilliseconds < 1000) return;
            var answer = _approvalAnswer;
            _approvalAnswer = null;
            _approvalText = null;
            Relayout();
            if (answer != null) answer(ok);
        }

        private static string FriendlyFolder(string folder)
        {
            var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (folder.StartsWith(downloads, StringComparison.OrdinalIgnoreCase))
                return "Descargas" + folder.Substring(downloads.Length);
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (folder.StartsWith(desktop, StringComparison.OrdinalIgnoreCase))
                return "Escritorio" + folder.Substring(desktop.Length);
            return folder;
        }

        private void FireConnectIp()
        {
            var h = ConnectIpClicked;
            if (h != null) h(_ipBox.Text);
        }

        private void Relayout()
        {
            SuspendLayout();
            int pad = Dpi.S(16);
            int width = Dpi.S(DesignWidth);
            int inner = width - pad * 2;
            int y = pad;

            _title.Location = new Point(pad + Dpi.S(30), y);
            _version.Location = new Point(width - pad - _version.PreferredWidth, y + Dpi.S(8));
            y += Dpi.S(36);

            _card.Snapshot = _snap;
            _card.Bounds = new Rectangle(pad, y, inner, Dpi.S(64));
            y += _card.Height + Dpi.S(12);

            bool asking = _approvalText != null;
            _approval.Visible = _approve.Visible = _reject.Visible = asking;
            if (asking)
            {
                _approval.Text = _approvalText;
                int ah = MeasureHeight(_approvalText, _approval.Font, inner);
                _approval.Bounds = new Rectangle(pad, y, inner, ah);
                y += ah + Dpi.S(8);
                int half = (inner - Dpi.S(8)) / 2;
                _approve.Bounds = new Rectangle(pad, y, half, Dpi.S(32));
                _reject.Bounds = new Rectangle(pad + half + Dpi.S(8), y, inner - half - Dpi.S(8), Dpi.S(32));
                y += Dpi.S(32) + Dpi.S(16);
            }

            _message.Text = _snap.Message ?? "";
            _message.ForeColor = _snap.MessageIsError ? Theme.TextError : Theme.TextSecondary;
            _message.MaximumSize = new Size(inner, 0);
            // Ojo: en WinForms, leer .Visible de un control da false si el panel está oculto,
            // así que el diseño usa variables propias y nunca lee .Visible.
            bool showMessage = _message.Text.Length > 0;
            _message.Visible = showMessage;
            if (showMessage)
            {
                int h = MeasureHeight(_message.Text, _message.Font, inner);
                _message.Bounds = new Rectangle(pad, y, inner, h);
                y += h + Dpi.S(12);
            }

            bool busy = _snap.Busy;
            _screen.Text = _screenOpen ? "Mostrar pantalla" : "Ver pantalla";
            _screen.Enabled = _snap.Connected && !busy;
            _screen.Bounds = new Rectangle(pad, y, inner, Dpi.S(36));
            y += _screen.Height + Dpi.S(8);

            bool showWifi = _snap.CanEnableWifi;
            _wifi.Visible = showWifi;
            _wifi.Enabled = !busy;
            if (showWifi)
            {
                _wifi.Bounds = new Rectangle(pad, y, inner, Dpi.S(32));
                y += _wifi.Height + Dpi.S(8);
            }

            bool showApp = _appButtonText != null;
            _appButton.Visible = showApp;
            if (showApp)
            {
                _appButton.Text = _appButtonText;
                _appButton.Enabled = !busy;
                _appButton.Bounds = new Rectangle(pad, y, inner, Dpi.S(32));
                y += _appButton.Height + Dpi.S(8);
            }

            bool offline = _snap.State == PhoneState.Disconnected;
            _ipToggle.Visible = offline;
            if (offline)
            {
                _ipToggle.Bounds = new Rectangle(pad - Dpi.S(1), y, inner, Dpi.S(22));
                y += _ipToggle.Height + Dpi.S(4);
            }

            bool ipRow = offline && _showIp;
            _ipBox.Visible = ipRow;
            _ipGo.Visible = ipRow;
            if (ipRow)
            {
                int goW = Dpi.S(92);
                int h = Dpi.S(30);
                _ipBox.Bounds = new Rectangle(pad, y + (h - _ipBox.PreferredHeight) / 2, inner - goW - Dpi.S(8), _ipBox.PreferredHeight);
                _ipGo.Bounds = new Rectangle(pad + inner - goW, y, goW, h);
                _ipGo.Enabled = !busy;
                y += h + Dpi.S(8);
            }

            bool showUpdate = _updateText != null;
            _updateButton.Visible = showUpdate;
            if (showUpdate)
            {
                _updateButton.Text = _updateText;
                _updateButton.Enabled = !_updateBusy;
                _updateButton.Bounds = new Rectangle(pad, y, inner, Dpi.S(32));
                y += _updateButton.Height + Dpi.S(8);
            }

            _filesLabel.Text = "Archivos recibidos en: " + FriendlyFolder(_receiveFolder);
            _filesLabel.Bounds = new Rectangle(pad - Dpi.S(3), y + Dpi.S(4), inner + Dpi.S(3), Dpi.S(18));
            y += Dpi.S(22);
            _openFolder.Bounds = new Rectangle(pad - Dpi.S(1), y, inner / 2, Dpi.S(22));
            _changeFolder.Bounds = new Rectangle(pad + inner / 2, y, inner / 2, Dpi.S(22));
            y += Dpi.S(26);

            _help.Visible = _showHelp;
            if (_showHelp)
            {
                int hh = MeasureHeight(_help.Text, _help.Font, inner);
                _help.Bounds = new Rectangle(pad, y + Dpi.S(4), inner, hh);
                y += hh + Dpi.S(12);
            }

            y += Dpi.S(12); // espacio antes de la línea del pie
            _helpLink.Text = _showHelp ? "Cerrar ayuda" : "Ayuda";
            int third = inner / 4;
            _helpLink.Bounds = new Rectangle(pad - Dpi.S(1), y, third, Dpi.S(24));
            _pinLink.Bounds = new Rectangle(pad + third, y, inner - third * 2, Dpi.S(24));
            _exitLink.Bounds = new Rectangle(pad + inner - third, y, third, Dpi.S(24));
            y += _helpLink.Height + Dpi.S(10);

            ClientSize = new Size(width, y);
            ResumeLayout(false);
            Invalidate();
            // Si el panel creció o se achicó (apareció o se fue un botón), volver a pegarlo
            // al reloj; si no, la parte de abajo queda debajo de la barra de tareas.
            if (Visible) PlaceNearClock();
        }

        /// <summary>Alto exacto de un texto que se parte en varias líneas dentro de un ancho.</summary>
        private static int MeasureHeight(string text, Font font, int width)
        {
            // Se mide un poco más angosto que el control para que nunca se parta distinto al dibujarlo.
            var size = TextRenderer.MeasureText(text ?? "", font, new Size(Math.Max(10, width - Dpi.S(8)), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            return size.Height + Dpi.S(4);
        }

        /// <summary>Coloca el panel junto al reloj, según dónde esté la barra de tareas.</summary>
        private void PlaceNearClock()
        {
            var screen = Screen.FromPoint(Cursor.Position);
            var wa = screen.WorkingArea;
            var b = screen.Bounds;
            int gap = Dpi.S(12);

            int x = wa.Right - Width - gap;
            int y = wa.Bottom - Height - gap;
            if (wa.Top > b.Top) y = wa.Top + gap;      // barra arriba
            if (wa.Left > b.Left) x = wa.Left + gap;   // barra a la izquierda
            Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
        }

        /// <summary>Tarjeta con el ícono del teléfono, su nombre y el estado.</summary>
        private sealed class DeviceCard : Control
        {
            private PhoneSnapshot _snap = new PhoneSnapshot();
            private readonly Font _nameFont = Theme.Strong();
            private readonly Font _statusFont = Theme.Small();

            public DeviceCard()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Background;
            }

            private bool _appLinked;
            public bool AppLinked
            {
                set { _appLinked = value; Invalidate(); }
            }

            public PhoneSnapshot Snapshot
            {
                set { _snap = value ?? new PhoneSnapshot(); Invalidate(); }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BackColor);

                var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                using (var path = Theme.RoundedRect(rect, Dpi.S(8)))
                using (var fill = new SolidBrush(Theme.Card))
                using (var pen = new Pen(Theme.CardBorder))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }

                Color stateColor;
                string status;
                switch (_snap.State)
                {
                    case PhoneState.Wifi: stateColor = Theme.Accent; status = "Conectado por Wi‑Fi"; break;
                    case PhoneState.Usb: stateColor = Theme.Accent; status = "Conectado por cable"; break;
                    case PhoneState.Unauthorized: stateColor = Theme.StatusWaiting; status = "Esperando permiso en el teléfono"; break;
                    case PhoneState.NoTools: stateColor = Theme.TextError; status = "kiddo no está completo"; break;
                    default: stateColor = Theme.StatusOff; status = "Desconectado"; break;
                }
                if (_appLinked)
                {
                    // La app del teléfono puede estar conectada aunque adb no lo esté (ej. tras reiniciar el teléfono).
                    if (!_snap.Connected) { stateColor = Theme.Accent; status = "App conectada"; }
                    else status += " · app activa";
                }

                // Círculo con el teléfono
                int circle = Dpi.S(40);
                int cx = Dpi.S(12);
                int cy = (Height - circle) / 2;
                using (var b = new SolidBrush(Color.FromArgb(0x38, 0x38, 0x38)))
                    g.FillEllipse(b, cx, cy, circle, circle);
                TrayIcons.DrawPhone(g, new RectangleF(cx + circle * 0.25f, cy + circle * 0.2f, circle * 0.5f, circle * 0.6f), stateColor);

                int textX = cx + circle + Dpi.S(12);
                int textW = Width - textX - Dpi.S(12);
                var name = string.IsNullOrEmpty(_snap.DeviceName) ? "Tu teléfono" : _snap.DeviceName;
                TextRenderer.DrawText(g, name, _nameFont, new Rectangle(textX, Dpi.S(12), textW, Dpi.S(22)), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

                int dot = Dpi.S(8);
                int statusY = Dpi.S(38);
                using (var b = new SolidBrush(stateColor))
                    g.FillEllipse(b, textX, statusY + Dpi.S(5), dot, dot);
                TextRenderer.DrawText(g, status, _statusFont, new Rectangle(textX + dot + Dpi.S(6), statusY, textW - dot - Dpi.S(6), Dpi.S(18)),
                    Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }
    }
}
