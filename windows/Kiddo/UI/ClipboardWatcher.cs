using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo.UI
{
    /// <summary>
    /// Avisa cuando copias un texto en Windows (sin revisar cada X segundos: Windows avisa solo).
    /// </summary>
    internal sealed class ClipboardWatcher : NativeWindow, IDisposable
    {
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        private string _ignoreText;

        /// <summary>Copiaste un texto en el PC.</summary>
        public event Action<string> TextCopied;

        public ClipboardWatcher()
        {
            CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
            AddClipboardFormatListener(Handle);
        }

        /// <summary>Pone un texto en el portapapeles sin volver a avisarlo (evita el "ping‑pong").</summary>
        public void SetFromPhone(string text)
        {
            _ignoreText = text;
            try { Clipboard.SetText(text); }
            catch (Exception ex) { Log.Error("Portapapeles", ex); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE)
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        var text = Clipboard.GetText();
                        if (text == _ignoreText) { _ignoreText = null; }
                        else if (text.Length > 0 && text.Length <= 1_000_000)
                        {
                            var h = TextCopied;
                            if (h != null) h(text);
                        }
                    }
                }
                catch
                {
                    // Otro programa tiene el portapapeles abierto; se ignora esta vez.
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                RemoveClipboardFormatListener(Handle);
                DestroyHandle();
            }
        }
    }
}
