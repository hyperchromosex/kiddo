using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Kiddo.Core.Transfer
{
    /// <summary>
    /// Todo lo de recibir archivos del teléfono: certificado, servidor, anuncio en la red
    /// y la lista de teléfonos de confianza (los que ya aprobaste una vez).
    /// </summary>
    internal sealed class TransferService : IDisposable
    {
        private readonly Settings _settings;
        private X509Certificate2 _cert;
        private string _fingerprint = "";
        private LocalSendServer _server;
        private LocalSendDiscovery _discovery;

        /// <summary>Pregunta al usuario si acepta a un teléfono nuevo. Bloquea hasta que responde.</summary>
        public Func<SenderInfo, int, bool> AskApproval = (s, n) => false;

        public event Action<SenderInfo, IList<string>> Received;
        public event Action<SenderInfo, string> TextReceived;

        /// <summary>Mensaje de error si no se pudo activar la recepción (o null si todo bien).</summary>
        public string Error { get; private set; }

        /// <summary>Envíos del PC al teléfono por la app kiddo.</summary>
        public readonly OfferStore Offers = new OfferStore();

        /// <summary>La recepción está activa (y por lo tanto también los envíos por la app kiddo).</summary>
        public bool Running => _server != null && Error == null;

        public event Action<OfferFile> OfferServed;

        public X509Certificate2 Certificate => _cert;
        public string Fingerprint => _fingerprint;
        public int Port => _server != null ? _server.Port : LocalSendServer.DefaultPort;

        public TransferService(Settings settings)
        {
            _settings = settings;
        }

        public string Alias => "kiddo · " + Environment.MachineName;

        public void Start()
        {
            try
            {
                if (_cert == null) LoadIdentity();

                _server = new LocalSendServer(_cert, SelfInfo)
                {
                    ApproveSender = Approve,
                    ReceiveFolder = () => _settings.ReceiveFolder,
                    Offers = Offers,
                };
                _server.OfferServed += f => { var h = OfferServed; if (h != null) h(f); };
                _server.Received += (s, files) => { var h = Received; if (h != null) h(s, files); };
                _server.TextReceived += (s, text) => { var h = TextReceived; if (h != null) h(s, text); };
                StartWithRetry(() => _server.Start(LocalSendServer.DefaultPort));

                _discovery = new LocalSendDiscovery(SelfInfo, _fingerprint);
                _discovery.Start();
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                Error = "Otro programa (¿LocalSend en el PC?) está usando el puerto 53317. Ciérralo y vuelve a abrir kiddo.";
                Log.Error(Error);
            }
            catch (Exception ex)
            {
                Error = "No se pudo activar la recepción de archivos.";
                Log.Error(Error, ex);
            }
        }

        /// <summary>Carga (o crea) el certificado del PC. Lo comparten la recepción y el enlace.</summary>
        public void LoadIdentity()
        {
            _cert = TlsIdentity.LoadOrCreate();
            _fingerprint = TlsIdentity.Fingerprint(_cert);
        }

        /// <summary>
        /// Abre un puerto reintentando unos segundos: justo después de actualizarse o reiniciarse,
        /// la copia anterior de kiddo puede tardar un momento en soltarlo.
        /// </summary>
        public static void StartWithRetry(Action start)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { start(); return; }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 10)
                {
                    Log.Info("Puerto ocupado, reintentando (" + attempt + ")");
                    // Versiones anteriores dejaban el puerto en manos del servidor de adb: cerrarlo lo libera.
                    if (attempt == 1 && AppPaths.ToolsPresent) Adb.KillServer();
                    System.Threading.Thread.Sleep(1500);
                }
            }
        }

        public Dictionary<string, object> SelfInfo()
        {
            return new Dictionary<string, object>
            {
                { "alias", Alias },
                { "version", "2.1" },
                { "deviceModel", "Windows" },
                { "deviceType", "desktop" },
                { "fingerprint", _fingerprint },
                { "port", _server != null && _server.Port > 0 ? _server.Port : LocalSendServer.DefaultPort },
                { "protocol", "https" },
                { "download", false },
            };
        }

        private bool Approve(SenderInfo sender, int fileCount)
        {
            // La app kiddo emparejada manda su token como PIN: se acepta sin preguntar.
            if (Kiddo.Core.Link.PhoneApp.TokenMatches(sender.Pin, _settings.LinkTokenHash) ||
                Kiddo.Core.Link.PhoneApp.TokenMatches(sender.Pin, _settings.PreviousLinkTokenHash)) return true;

            // Otros (la app LocalSend): se pregunta SIEMPRE. Su "huella" la dice el mismo teléfono y
            // cualquiera en el Wi‑Fi podría copiarla, así que no sirve para recordar a nadie.
            bool ok = AskApproval(sender, fileCount);
            Log.Info((ok ? "Envío aceptado de " : "Envío rechazado de ") + sender.DisplayName + " (" + sender.Ip + ")");
            return ok;
        }

        /// <summary>Abre la carpeta de recibidos (y marca un archivo si se indica).</summary>
        public static void OpenFolder(string folder, string selectFile = null)
        {
            try
            {
                if (selectFile != null && File.Exists(selectFile))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + selectFile + "\"");
                else
                {
                    Directory.CreateDirectory(folder);
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
                }
            }
            catch (Exception ex) { Log.Error("No se pudo abrir la carpeta", ex); }
        }

        public void Dispose()
        {
            if (_discovery != null) _discovery.Dispose();
            if (_server != null) _server.Dispose();
            if (_cert != null) _cert.Dispose();
        }
    }
}
