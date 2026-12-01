using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Kiddo.Core;

namespace Kiddo.UI
{
    /// <summary>
    /// Íconos de la bandeja hechos a partir de la estrella de kiddo (kiddo.ico):
    /// - desconectado: estrella atenuada
    /// - conectado: estrella con un puntito azul
    /// - esperando permiso en el teléfono: estrella con un puntito amarillo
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
            using (var star = LoadStar(size))
            {
                Disconnected = Make(star, size, 0.45f, Color.Empty, 0);
                Connected = Make(star, size, 1f, Theme.Accent, 1);
                Waiting = Make(star, size, 1f, Theme.StatusWaiting, 2);
            }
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

        private Icon Make(Bitmap star, Size size, float opacity, Color dot, int slot)
        {
            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;

                    if (opacity >= 1f)
                    {
                        g.DrawImage(star, 0, 0, size.Width, size.Height);
                    }
                    else
                    {
                        var matrix = new ColorMatrix { Matrix33 = opacity };
                        using (var attrs = new ImageAttributes())
                        {
                            attrs.SetColorMatrix(matrix);
                            g.DrawImage(star, new Rectangle(Point.Empty, size), 0, 0, star.Width, star.Height, GraphicsUnit.Pixel, attrs);
                        }
                    }

                    if (!dot.IsEmpty)
                    {
                        // Puntito en la esquina inferior derecha, con borde oscuro para que se vea sobre cualquier fondo.
                        float d = Math.Max(5f, size.Width * 0.36f);
                        var r = new RectangleF(size.Width - d - 0.5f, size.Height - d - 0.5f, d, d);
                        using (var border = new SolidBrush(Theme.Background))
                            g.FillEllipse(border, RectangleF.Inflate(r, 1f, 1f));
                        using (var fill = new SolidBrush(dot))
                            g.FillEllipse(fill, r);
                    }
                }
                var handle = bmp.GetHicon();
                _handles[slot] = handle;
                return Icon.FromHandle(handle);
            }
        }

        /// <summary>Dibuja un teléfono pequeño (se usa en la tarjeta del panel).</summary>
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

        public void Dispose()
        {
            foreach (var h in _handles)
                if (h != IntPtr.Zero) Native.DestroyIcon(h);
        }
    }
}
