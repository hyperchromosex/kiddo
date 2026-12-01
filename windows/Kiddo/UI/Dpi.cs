using System;
using System.Drawing;

namespace Kiddo.UI
{
    /// <summary>Escala tamaños según el zoom de Windows (100 %, 125 %, 150 %…).</summary>
    internal static class Dpi
    {
        private static float _factor;

        public static float Factor
        {
            get
            {
                if (_factor > 0) return _factor;
                try
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero)) _factor = g.DpiX / 96f;
                }
                catch { _factor = 1f; }
                if (_factor <= 0) _factor = 1f;
                return _factor;
            }
        }

        /// <summary>Convierte píxeles "de diseño" (a 100 %) en píxeles reales.</summary>
        public static int S(int px) => (int)Math.Round(px * Factor);
    }
}
