using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Kiddo.UI
{
    /// <summary>
    /// Colores y letras de kiddo: estilo Windows 11, siempre oscuro, azul sobre gris oscuro.
    /// Cambiar un color aquí lo cambia en toda la app.
    /// </summary>
    internal static class Theme
    {
        // Fondos (grises oscuros de Windows 11)
        public static readonly Color Background = Color.FromArgb(0x20, 0x20, 0x20);
        public static readonly Color Card = Color.FromArgb(0x2B, 0x2B, 0x2B);
        public static readonly Color CardBorder = Color.FromArgb(0x3A, 0x3A, 0x3A);
        public static readonly Color Divider = Color.FromArgb(0x33, 0x33, 0x33);
        public static readonly Color WindowBorder = Color.FromArgb(0x45, 0x45, 0x45);

        // Texto
        public static readonly Color Text = Color.FromArgb(0xFF, 0xFF, 0xFF);
        public static readonly Color TextSecondary = Color.FromArgb(0xB4, 0xB4, 0xB4);
        public static readonly Color TextError = Color.FromArgb(0xFF, 0x99, 0xA4);

        // Azul de acento (el de Windows 11 en modo oscuro)
        public static readonly Color Accent = Color.FromArgb(0x4C, 0xC2, 0xFF);
        public static readonly Color AccentHover = Color.FromArgb(0x47, 0xB1, 0xE8);
        public static readonly Color AccentPressed = Color.FromArgb(0x42, 0xA1, 0xD2);
        public static readonly Color OnAccent = Color.FromArgb(0x00, 0x00, 0x00);

        // Botón secundario
        public static readonly Color Secondary = Color.FromArgb(0x2D, 0x2D, 0x2D);
        public static readonly Color SecondaryHover = Color.FromArgb(0x35, 0x35, 0x35);
        public static readonly Color SecondaryPressed = Color.FromArgb(0x28, 0x28, 0x28);
        public static readonly Color SecondaryBorder = Color.FromArgb(0x40, 0x40, 0x40);

        // Estados
        public static readonly Color StatusOff = Color.FromArgb(0xB4, 0xB4, 0xB4);
        public static readonly Color StatusWaiting = Color.FromArgb(0xFC, 0xE1, 0x00);

        public static int ToRgb(Color c) => (c.R << 16) | (c.G << 8) | c.B;

        // Letras: Segoe UI Variable (Windows 11) o Segoe UI (Windows 10)
        private static string _family;
        private static string Family
        {
            get
            {
                if (_family != null) return _family;
                using (var f = new Font("Segoe UI Variable Text", 9f))
                    _family = f.Name == "Segoe UI Variable Text" ? f.Name : "Segoe UI";
                return _family;
            }
        }

        private static string _semiboldFamily;
        private static string SemiboldFamily
        {
            get
            {
                if (_semiboldFamily != null) return _semiboldFamily;
                var wanted = Family == "Segoe UI" ? "Segoe UI Semibold" : "Segoe UI Variable Text Semibold";
                using (var f = new Font(wanted, 9f))
                    _semiboldFamily = f.Name == wanted ? wanted : "Segoe UI Semibold";
                return _semiboldFamily;
            }
        }

        public static Font Body() => new Font(Family, 9.5f);
        public static Font Small() => new Font(Family, 8.5f);
        public static Font Strong() => new Font(SemiboldFamily, 10f);
        public static Font Title() => new Font(SemiboldFamily, 13f);
        public static Font Button() => new Font(SemiboldFamily, 9.5f);

        public static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
