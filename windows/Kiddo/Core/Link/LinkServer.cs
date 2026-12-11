using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Kiddo.Core.Transfer;

namespace Kiddo.Core.Link
{
    /// <summary>
    /// El enlace permanente con la app kiddo del teléfono (ver protocol/PROTOCOL.md):
    /// conexión cifrada en el puerto 53318, portapapeles y avisos de archivos.
    /// </summary>
    internal sealed class LinkServer : IDisposable
    {
        public const int DefaultPort = 53318;
        private const int MaxLine = 2 * 1024 * 1024;
        private static readonly TimeSpan BeaconEvery = TimeSpan.FromSeconds(5);

        private readonly X509Certificate2 _cert;
        private readonly string _fingerprint;
        private readonly Func<string, bool> _checkToken;
        private readonly object _lock = new object();
        private TcpListener _listener;
        private Thread _acceptThread, _beaconThread;
        private volatile bool _stopping;
        private Session _current;

        /// <summary>La app del teléfono se conectó (nombre del teléfono). Llega en otro hilo.</summary>
        public event Action<string> Connected;
        public event Action Disconnected;
        /// <summary>El teléfono copió un texto.</summary>
        public event Action<string> ClipReceived;
        /// <summary>La app del teléfono intentó conectarse con un token que ya no vale.</summary>
        public event Action Denied;
        /// <summary>El usuario tocó "Desconectar" en el teléfono: cerrar todo, pantalla incluida.</summary>
        public event Action DisconnectRequested;
        /// <summary>La app terminó de descargar un envío del PC: (id del envío, recibidos, fallidos, error).</summary>
        public event Action<string, int, int, string> OfferDone;

        /// <summary>Conexiones sin saludar todavía, como máximo (para que nadie sature el PC).</summary>
        private const int MaxPending = 8;
        private int _pending;

        public int Port { get; private set; }

        public LinkServer(X509Certificate2 cert, string fingerprint, Func<string, bool> checkToken)
        {
            _cert = cert;
            _fingerprint = fingerprint;
            _checkToken = checkToken;
        }

        public bool IsConnected { get { lock (_lock) return _current != null; } }
        public string PhoneName { get { lock (_lock) return _current != null ? _current.Name : null; } }

        /// <summary>La app conectada sabe descargar envíos del PC (desde la versión 0.5.0).</summary>
        public bool SupportsOffers
        {
            get
            {
                Version v;
                lock (_lock) return _current != null && Version.TryParse(_current.AppVersion, out v) && v >= new Version(0, 5, 0);
            }
        }

        private sealed class Session
        {
            public TcpClient Client;
            public Stream Stream;
            public string Name = "";
            public string AppVersion = "";
            public readonly object WriteLock = new object();
        }

        public void Start(int port = DefaultPort)
        {
            _listener = new TcpListener(IPAddress.Any, port);
            Native.NoInherit(_listener.Server);
            // Sin "uso exclusivo": con él, Windows no deja reabrir el puerto durante unos minutos
            // después de cerrar kiddo (conexiones en TIME_WAIT), y el teléfono no podía conectarse.
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "kiddo-link" };
            _acceptThread.Start();
            _beaconThread = new Thread(BeaconLoop) { IsBackground = true, Name = "kiddo-beacon" };
            _beaconThread.Start();
            Log.Info("Enlace con la app del teléfono activo en el puerto " + Port);
        }

        /// <summary>Envía un mensaje a la app del teléfono (si está conectada).</summary>
        public bool Send(Dictionary<string, object> message)
        {
            Session s;
            lock (_lock) s = _current;
            if (s == null) return false;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(Json.Write(message) + "\n");
                lock (s.WriteLock)
                {
                    s.Stream.Write(bytes, 0, bytes.Length);
                    s.Stream.Flush();
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("No se pudo enviar al teléfono: " + ex.Message);
                Drop(s);
                return false;
            }
        }

        /// <summary>Cierra la conexión actual (por ejemplo, antes de emparejar de nuevo).</summary>
        public void DropCurrent()
        {
            Session s;
            lock (_lock) s = _current;
            if (s != null) Drop(s);
        }

        /// <summary>Avisa a la app del teléfono que kiddo se cierra (para que deje de buscar).</summary>
        public void SendBye() =>
            Send(new Dictionary<string, object> { { "t", "bye" } });

        public void SendClip(string text) =>
            Send(new Dictionary<string, object> { { "t", "clip" }, { "text", text } });

        public void SendFiles(IList<string> phonePaths) =>
            Send(new Dictionary<string, object> { { "t", "files" }, { "paths", phonePaths } });

        /// <summary>Le ofrece archivos a la app: ella los descarga del PC (puerto de recepción) con la clave de cada uno.</summary>
        public bool SendOffer(Transfer.Offer offer, int downloadPort)
        {
            var files = new List<object>();
            foreach (var f in offer.Files)
                files.Add(new Dictionary<string, object> { { "id", f.Id }, { "name", f.Name }, { "size", f.Size }, { "token", f.Token } });
            return Send(new Dictionary<string, object> { { "t", "offer" }, { "id", offer.Id }, { "port", downloadPort }, { "files", files } });
        }

        // ------------------------------------------------------------------ conexiones

        private void AcceptLoop()
        {
            while (!_stopping)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (_stopping) return; Thread.Sleep(200); continue; }
                Native.NoInherit(client.Client);
                if (Interlocked.Increment(ref _pending) > MaxPending)
                {
                    Interlocked.Decrement(ref _pending);
                    try { client.Close(); } catch { }
                    continue;
                }
                var t = new Thread(() => Handle(client)) { IsBackground = true, Name = "kiddo-link-session" };
                t.Start();
            }
        }

        private void Handle(TcpClient client)
        {
            var remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            Session session = null;
            bool pending = true;
            try
            {
                client.ReceiveTimeout = 10000; // saludo: debe llegar rápido
                client.SendTimeout = 20000;
                client.NoDelay = true;
                Log.Info("Enlace: intento de conexión desde " + remote);
                var ssl = new SslStream(client.GetStream(), false);
                ssl.AuthenticateAsServer(_cert, false, SslProtocols.Tls12, false);
                var reader = new LineReader(ssl, MaxLine);

                // 1) Saludo con el token del emparejamiento.
                var hello = Json.Read(reader.ReadLine(64 * 1024) ?? "");
                Interlocked.Decrement(ref _pending);
                pending = false;
                if (Json.Str(hello, "t") != "hello" || !_checkToken(Json.Str(hello, "token") ?? ""))
                {
                    Log.Info("Enlace rechazado desde " + remote + " (token inválido)");
                    WriteRaw(ssl, new Dictionary<string, object> { { "t", "denied" } });
                    var hd = Denied;
                    if (hd != null) hd();
                    return;
                }

                client.ReceiveTimeout = 75000; // el teléfono manda "ping" cada 25 s
                session = new Session
                {
                    Client = client,
                    Stream = ssl,
                    Name = Json.Str(hello, "name") ?? "teléfono",
                    AppVersion = Json.Str(hello, "app") ?? "",
                };
                Session previous;
                lock (_lock) { previous = _current; _current = session; }
                if (previous != null) Close(previous);

                WriteRaw(ssl, new Dictionary<string, object> { { "t", "welcome" }, { "pc", Environment.MachineName } });
                Log.Info("App del teléfono conectada: " + session.Name + " (" + remote + ")");
                var hc = Connected;
                if (hc != null) hc(session.Name);

                // 2) Mensajes.
                string line;
                while (!_stopping && (line = reader.ReadLine(MaxLine)) != null)
                {
                    if (line.Length == 0) continue;
                    var msg = Json.Read(line);
                    switch (Json.Str(msg, "t"))
                    {
                        case "ping":
                            lock (session.WriteLock) WriteRaw(ssl, new Dictionary<string, object> { { "t", "pong" } });
                            break;
                        case "disconnect":
                            var hdis = DisconnectRequested;
                            if (hdis != null) hdis();
                            break;
                        case "offer-done":
                            var hod = OfferDone;
                            if (hod != null)
                                hod(Json.Str(msg, "id") ?? "", (int)Json.Long(msg, "ok"), (int)Json.Long(msg, "failed"), Json.Str(msg, "error"));
                            break;
                        case "clip":
                            var text = Json.Str(msg, "text");
                            var h = ClipReceived;
                            if (!string.IsNullOrEmpty(text) && h != null) h(text);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_stopping) Log.Info("Enlace con " + remote + " terminó: " + ex.Message);
            }
            finally
            {
                if (pending) Interlocked.Decrement(ref _pending);
                if (session != null) Drop(session);
                try { client.Close(); } catch { }
            }
        }

        private void Drop(Session s)
        {
            bool wasCurrent;
            lock (_lock)
            {
                wasCurrent = ReferenceEquals(_current, s);
                if (wasCurrent) _current = null;
            }
            Close(s);
            if (wasCurrent)
            {
                Log.Info("App del teléfono desconectada");
                var h = Disconnected;
                if (h != null) h();
            }
        }

        private static void Close(Session s)
        {
            try { s.Stream.Dispose(); } catch { }
            try { s.Client.Close(); } catch { }
        }

        private static void WriteRaw(Stream stream, Dictionary<string, object> message)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Write(message) + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        // ------------------------------------------------------------------ faro

        /// <summary>Mientras la app no esté conectada, avisa "aquí está tu PC" cada 5 s.</summary>
        private void BeaconLoop()
        {
            var payload = Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object>
            {
                { "kiddo", 1 }, { "fp", _fingerprint }, { "port", Port },
            }));
            var target = new IPEndPoint(LocalSendDiscovery.Group, DefaultPort);
            while (!_stopping)
            {
                if (!IsConnected)
                {
                    foreach (var local in LocalSendDiscovery.LocalIPv4Addresses())
                    {
                        try
                        {
                            using (var udp = new UdpClient(new IPEndPoint(local, 0)))
                            {
                                Native.NoInherit(udp.Client);
                                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                                udp.Send(payload, payload.Length, target);
                            }
                        }
                        catch { /* red sin multicast: el teléfono igual prueba las IPs conocidas */ }
                    }
                }
                Thread.Sleep(BeaconEvery);
            }
        }

        public void Dispose()
        {
            _stopping = true;
            try { if (_listener != null) _listener.Stop(); } catch { }
            Session s;
            lock (_lock) { s = _current; _current = null; }
            if (s != null) Close(s);
        }

        /// <summary>Lee líneas UTF‑8 con un tamaño máximo (para que nadie pueda agotar la memoria).</summary>
        private sealed class LineReader
        {
            private readonly Stream _stream;
            private readonly byte[] _buffer = new byte[8192];
            private int _pos, _len;

            public LineReader(Stream stream, int max) { _stream = stream; }

            public string ReadLine(int maxBytes)
            {
                var line = new MemoryStream();
                while (true)
                {
                    if (_pos >= _len)
                    {
                        _len = _stream.Read(_buffer, 0, _buffer.Length);
                        _pos = 0;
                        if (_len <= 0) return line.Length > 0 ? Encoding.UTF8.GetString(line.ToArray()) : null;
                    }
                    byte b = _buffer[_pos++];
                    if (b == (byte)'\n') return Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
                    line.WriteByte(b);
                    if (line.Length > maxBytes) throw new InvalidDataException("Mensaje demasiado grande");
                }
            }
        }
    }
}
