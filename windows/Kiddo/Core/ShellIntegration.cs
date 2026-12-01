using System;
using Microsoft.Win32;

namespace Kiddo.Core
{
    /// <summary>
    /// Agrega "Enviar a mi teléfono" al clic derecho del Explorador de archivos
    /// (para archivos y carpetas). Solo para tu usuario, sin permisos de administrador.
    ///
    /// En Windows 11 aparece en "Mostrar más opciones" (o con Shift + clic derecho);
    /// el menú corto de Windows 11 solo admite apps instaladas desde la Tienda.
    /// </summary>
    internal static class ShellIntegration
    {
        private const string VerbName = "kiddo.send";
        private const string Label = "Enviar a mi teléfono";
        private static readonly string[] Targets = { @"Software\Classes\*\shell\", @"Software\Classes\Directory\shell\" };

        /// <summary>Registra (o actualiza si kiddo cambió de carpeta) la opción del menú.</summary>
        public static void Register(string exePath)
        {
            var command = "\"" + exePath + "\" --send \"%1\"";
            foreach (var target in Targets)
            {
                try
                {
                    using (var verb = Registry.CurrentUser.CreateSubKey(target + VerbName))
                    {
                        if (verb == null) continue;
                        verb.SetValue("", Label);
                        verb.SetValue("MUIVerb", Label);
                        verb.SetValue("Icon", "\"" + exePath + "\",0");
                        // Con varios archivos seleccionados, Windows abre kiddo una vez por archivo;
                        // kiddo los junta en un solo envío.
                        verb.SetValue("MultiSelectModel", "Player");
                        using (var cmd = verb.CreateSubKey("command"))
                        {
                            if (cmd != null && (cmd.GetValue("") as string) != command) cmd.SetValue("", command);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("No se pudo agregar la opción del clic derecho", ex);
                }
            }
        }

        public static void Unregister()
        {
            foreach (var target in Targets)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(target + VerbName, false); }
                catch { }
            }
        }
    }
}
