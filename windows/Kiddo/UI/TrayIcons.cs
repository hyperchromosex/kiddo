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
        /// Celular de líneas: contorno redondeado, cámara y bocina arriba, barra abajo.
        /// Se ve bien desde 16 px (ícono de la bandeja) hasta tamaños grandes.
        /// </summary>
        public static void DrawPhone(Graphics g, RectangleF area, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = area.Height * 0.94f;
            float w = h * 0.56f;
            float x = area.X + (area.Width - w) / 2f;
            float y = area.Y + (area.Height - h) / 2f;
            float stroke = Math.Max(1.3f, w * 0.1f);
            var body = new RectangleF(x + stroke / 2, y + stroke / 2, w - stroke, h - stroke);

            using (var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                using (var path = Theme.RoundedRect(body, w * 0.24f))
                    g.DrawPath(pen, path);

                float detail = Math.Max(1f, stroke * 0.75f);
                using (var thin = new Pen(color, detail) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    // Barra de abajo
                    float by = y + h * 0.86f;
                    g.DrawLine(thin, x + w * 0.36f, by, x + w * 0.64f, by);

                    // Bocina y cámara arriba (solo si hay espacio para que no se vea como una mancha)
                    float ty = y + h * 0.13f;
                    if (h >= 18f)
                    {
                        g.DrawLine(thin, x + w * 0.48f, ty, x + w * 0.62f, ty);
                        float cam = detail * 1.1f;
                        g.FillEllipse(brush, x + w * 0.38f - cam / 2, ty - cam / 2, cam, cam);
                    }
                    else
                    {
                        g.DrawLine(thin, x + w * 0.42f, ty, x + w * 0.58f, ty);
                    }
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
