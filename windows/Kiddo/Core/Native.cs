using System;
using System.Runtime.InteropServices;

namespace Kiddo.Core
{
    /// <summary>Funciones de Windows que .NET no trae listas (esquinas redondeadas, modo oscuro, ventanas).</summary>
    internal static class Native
    {
        public const int SW_RESTORE = 9;

        // DwmSetWindowAttribute
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWCP_ROUND = 2;

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern bool DestroyIcon(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr hObject, int dwMask, int dwFlags);

        /// <summary>
        /// Evita que los programas que abre kiddo (adb, scrcpy) "hereden" este socket.
        /// En .NET Framework se heredan por defecto: el servidor de adb, que sigue vivo
        /// después de cerrar kiddo, se quedaba con los puertos 53317/53318 y la siguiente
        /// copia de kiddo no podía abrirlos.
        /// </summary>
        public static void NoInherit(System.Net.Sockets.Socket socket)
        {
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    SetHandleInformation(socket.Handle, 1 /* HANDLE_FLAG_INHERIT */, 0);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Esquinas redondeadas y borde de Windows 11 (en Windows 10 no hace nada).</summary>
        public static void ApplyWindows11Look(IntPtr hwnd, int borderColorRgb)
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                // DWM espera el color como 0x00BBGGRR.
                int r = (borderColorRgb >> 16) & 0xFF, g = (borderColorRgb >> 8) & 0xFF, b = borderColorRgb & 0xFF;
                int colorref = (b << 16) | (g << 8) | r;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref colorref, sizeof(int));
            }
            catch
            {
                // Versiones viejas de Windows: se queda con esquinas rectas.
            }
        }
    }
}
