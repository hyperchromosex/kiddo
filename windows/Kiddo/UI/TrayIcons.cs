using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo.UI
{
    /// <summary>
    /// Íconos de la bandeja dibujados al vuelo (no hay archivos de imagen):
    /// gris = desconectado, azul = conectado.
    /// </summary>
    internal sealed class TrayIcons : IDisposable
    {
        public readonly Icon Disconnected;
        public readonly Icon Connected;
        public readonly Icon Waiting;

        private readonly IntPtr[] _handles = new IntPtr[3];

        public TrayIcons()
        {
            var size = SystemInformation.SmallIconSize;
            Disconnected = Make(size, Theme.StatusOff, false, 0);
            Connected = Make(size, Theme.Accent, true, 1);
            Waiting = Make(size, Theme.StatusWaiting, false, 2);
        }

        /// <summary>Dibuja un teléfono pequeño. Relleno = conectado; solo borde = desconectado.</summary>
        public static void DrawPhone(Graphics g, RectangleF area, Color color, bool filled, Color screenColor)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = area.Height * 0.92f;
            float w = h * 0.58f;
            float x = area.X + (area.Width - w) / 2f;
            float y = area.Y + (area.Height - h) / 2f;
            float stroke = Math.Max(1.2f, area.Height / 11f);
            var body = new RectangleF(x + stroke / 2, y + stroke / 2, w - stroke, h - stroke);

            using (var path = Theme.RoundedRect(body, w * 0.22f))
            {
                if (filled)
                {
                    using (var b = new SolidBrush(color)) g.FillPath(b, path);
                    // "pantalla" del teléfono
                    var screen = RectangleF.Inflate(body, -stroke * 1.1f, -stroke * 1.6f);
                    using (var sp = Theme.RoundedRect(screen, w * 0.08f))
                    using (var sb = new SolidBrush(screenColor))
                        g.FillPath(sb, sp);
                }
                else
                {
                    using (var p = new Pen(color, stroke)) g.DrawPath(p, path);
                }
            }
        }

        private Icon Make(Size size, Color color, bool filled, int slot)
        {
            using (var bmp = new Bitmap(size.Width, size.Height))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    DrawPhone(g, new RectangleF(0, 0, size.Width, size.Height), color, filled, Theme.Background);
                }
                var handle = bmp.GetHicon();
                _handles[slot] = handle;
                return Icon.FromHandle(handle);
            }
        }

        public void Dispose()
        {
            foreach (var h in _handles)
                if (h != IntPtr.Zero) Native.DestroyIcon(h);
        }
    }
}
