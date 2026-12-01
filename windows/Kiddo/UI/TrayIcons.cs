using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo.UI
{
    /// <summary>
    /// Íconos de la bandeja: un celular de líneas (dibujado al vuelo) cuyo color indica el estado:
    /// gris = desconectado, azul = conectado, amarillo = esperando "Permitir" en el teléfono.
    /// (El ícono del programa sigue siendo la estrella, kiddo.ico.)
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
            Disconnected = Make(size, Theme.StatusOff, 0);
            Connected = Make(size, Theme.Accent, 1);
            Waiting = Make(size, Theme.StatusWaiting, 2);
        }

        /// <summary>La estrella de kiddo al tamaño pedido (usa el tamaño más cercano dentro del .ico).</summary>
        public static Bitmap LoadStar(Size size)
        {
            using (var stream = typeof(TrayIcons).Assembly.GetManifestResourceStream("kiddo.ico"))
            {
                if (stream == null) return new Bitmap(size.Width, size.Height);
                using (var icon = new Icon(stream, size))
                using (var bmp = icon.ToBitmap())
                {
                    if (bmp.Size == size) return new Bitmap(bmp);
                    var scaled = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(bmp, new Rectangle(Point.Empty, size));
                    }
                    return scaled;
                }
            }
        }

        private Icon Make(Size size, Color color, int slot)
        {
            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    DrawPhone(g, new RectangleF(0, 0, size.Width, size.Height), color);
                }
                var handle = bmp.GetHicon();
                _handles[slot] = handle;
                return Icon.FromHandle(handle);
            }
        }

        /// <summary>
        /// Celular de líneas: contorno redondeado grueso con un relleno suave, bocina arriba y barra abajo.
        /// Las medidas se ajustan a píxeles enteros para que en la bandeja (16–24 px) se vea nítido,
        /// del mismo grosor que los íconos de Wi‑Fi y sonido de Windows.
        /// </summary>
        public static void DrawPhone(Graphics g, RectangleF area, Color color)
        {
            float size = Math.Min(area.Width, area.Height);
            float stroke = (float)Math.Max(2.0, Math.Round(size / 8.0));
            float h = (float)Math.Round(size);
            float w = (float)Math.Round(h * 0.66f);
            float x = (float)Math.Round(area.X + (area.Width - w) / 2f);
            float y = (float)Math.Round(area.Y + (area.Height - h) / 2f);

            // El trazo se centra en el borde: medio grosor hacia adentro para que no se corte.
            var body = new RectangleF(x + stroke / 2f, y + stroke / 2f, w - stroke, h - stroke);
            float radius = Math.Max(2.5f, w * 0.26f);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var path = Theme.RoundedRect(body, radius))
            {
                // Relleno suave: le da "peso" al ícono, como los de Windows.
                using (var tint = new SolidBrush(Color.FromArgb(70, color)))
                    g.FillPath(tint, path);
                using (var pen = new Pen(color, stroke))
                    g.DrawPath(pen, path);
            }

            using (var brush = new SolidBrush(color))
            {
                float detail = Math.Max(1f, (float)Math.Round(stroke * 0.6f));
                // Barra de abajo
                float barW = (float)Math.Round(w * 0.36f);
                float barY = (float)Math.Round(y + h - stroke - detail - Math.Max(1f, h * 0.08f));
                g.FillRectangle(brush, (float)Math.Round(x + (w - barW) / 2f), barY, barW, detail);
                // Bocina de arriba (desde 20 px; a 16 px se vería como una mancha)
                if (h >= 20f)
                {
                    float topW = (float)Math.Round(w * 0.28f);
                    float topY = (float)Math.Round(y + stroke + Math.Max(1f, h * 0.08f));
                    g.FillRectangle(brush, (float)Math.Round(x + (w - topW) / 2f), topY, topW, detail);
                }
            }
        }

        public void Dispose()
        {
            foreach (var h in _handles)
                if (h != IntPtr.Zero) Native.DestroyIcon(h);
        }
    }
}
