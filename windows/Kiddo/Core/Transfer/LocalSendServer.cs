using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Web.Script.Serialization;

namespace Kiddo.Core.Transfer
{
    /// <summary>Quién está enviando (datos que manda la app LocalSend del teléfono).</summary>
    internal sealed class SenderInfo
    {
        public string Alias = "";
        public string Fingerprint = "";
        public string DeviceModel = "";
        public string Ip = "";
        /// <summary>PIN que mandó (la app kiddo manda su token de emparejamiento).</summary>
        public string Pin;

        public string DisplayName =>
            !string.IsNullOrEmpty(Alias) ? Alias : !string.IsNullOrEmpty(DeviceModel) ? DeviceModel : Ip;
    }

    /// <summary>
    /// Recibe archivos del teléfono con el protocolo de LocalSend v2.1
    /// (https://github.com/localsend/protocol). Así la app LocalSend del teléfono
    /// ve a kiddo como un equipo más y le puede mandar fotos, videos, documentos o texto.
    /// </summary>
    internal sealed class LocalSendServer : IDisposable
    {
        public const int DefaultPort = 53317;
        private const string Api = "/api/localsend/v2/";
        private const string DownloadPath = "/kiddo/v1/download";
        /// <summary>Conexiones atendidas a la vez como máximo (para que nadie en la red pueda saturar el PC).</summary>
        private const int MaxConnections = 16;
        private int _active;
        private static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(2);

        private readonly X509Certificate2 _cert;
        private readonly Func<Dictionary<string, object>> _selfInfo;
        private readonly object _lock = new object();
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopping;
        private Session _session;

        /// <summary>Pregunta si se aceptan archivos de alguien (puede bloquear mientras el usuario decide).</summary>
        public Func<SenderInfo, int, bool> ApproveSender = (s, n) => false;

        /// <summary>Archivos que el PC ofrece a la app kiddo (envíos PC → teléfono). Null = no se ofrece nada.</summary>
        public OfferStore Offers;

        /// <summary>Se terminó de entregar un archivo ofrecido.</summary>
        public event Action<OfferFile> OfferServed;

        /// <summary>Carpeta donde se guardan los archivos recibidos.</summary>
        public Func<string> ReceiveFolder = () => Path.GetTempPath();

        /// <summary>Terminaron de llegar todos los archivos de un envío (lista de rutas guardadas).</summary>
        public event Action<SenderInfo, IList<string>> Received;

        /// <summary>Llegó un texto (LocalSend manda los mensajes como texto).</summary>
        public event Action<SenderInfo, string> TextReceived;

        public int Port { get; private set; }

        public LocalSendServer(X509Certificate2 cert, Func<Dictionary<string, object>> selfInfo)
        {
            _cert = cert;
            _selfInfo = selfInfo;
        }

        private sealed class IncomingFile
        {
            public string Id, FileName, FileType, Sha256, Token, SavedPath;
            public long Size;
            public bool Done;
        }

        private sealed class Session
        {
            public string Id;
            public SenderInfo Sender;
            public Dictionary<string, IncomingFile> Files = new Dictionary<string, IncomingFile>();
            public string Folder;
            public DateTime LastActivity = DateTime.UtcNow;
        }

        public void Start(int port = DefaultPort)
        {
            _listener = new TcpListener(IPAddress.Any, port);
            Native.NoInherit(_listener.Server);
            // Sin "uso exclusivo": con él, Windows no deja reabrir el puerto durante unos minutos
            // después de cerrar kiddo (conexiones en TIME_WAIT), y el teléfono no podía conectarse.
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "kiddo-localsend" };
            _acceptThread.Start();
            Log.Info("Recepción de archivos activa en el puerto " + Port);
        }

        private void AcceptLoop()
        {
            while (!_stopping)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (_stopping) return; Thread.Sleep(200); continue; }
                Native.NoInherit(client.Client);
                if (Interlocked.Increment(ref _active) > MaxConnections)
                {
                    Interlocked.Decrement(ref _active);
                    try { client.Close(); } catch { }
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Handle(client); }
                    finally { Interlocked.Decrement(ref _active); }
                });
            }
        }

        private void Handle(TcpClient client)
        {
            using (client)
            {
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                try
                {
                    // El saludo cifrado y los encabezados deben llegar rápido; después hay más paciencia.
                    client.ReceiveTimeout = 15000;
                    client.SendTimeout = 60000;
                    Stream stream = client.GetStream();
                    SslStream ssl = null;
                    if (_cert != null)
                    {
                        ssl = new SslStream(stream, false);
                        ssl.AuthenticateAsServer(_cert, false, SslProtocols.Tls12, false);
                        stream = ssl;
                    }
                    using (ssl)
                    {
                        var req = MiniHttp.ReadRequest(stream, remote);
                        client.ReceiveTimeout = 60000;
                        if (req != null)
                        {
                            Route(req, stream);
                            // Si rechazamos sin leer todo lo que mandó, leer un poco más antes de cerrar:
                            // así el teléfono recibe la respuesta en vez de "conexión cortada".
                            Drain(req.Body, 1 << 20);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!_stopping) Log.Info("Conexión de " + remote + " terminó con error: " + ex.Message);
                }
            }
        }

        private static void Drain(Stream body, int maxBytes)
        {
            try
            {
                var buffer = new byte[8192];
                int total = 0, n;
                while (total < maxBytes && (n = body.Read(buffer, 0, buffer.Length)) > 0) total += n;
            }
            catch { }
        }

        private void Route(HttpRequest req, Stream stream)
        {
            if (req.Path == DownloadPath)
            {
                ServeOffered(req, stream);
                return;
            }
            if (!req.Path.StartsWith(Api, StringComparison.Ordinal))
            {
                MiniHttp.WriteEmpty(stream, 404);
                return;
            }
            var action = req.Path.Substring(Api.Length).TrimEnd('/');

            switch (action)
            {
                case "info":
                    MiniHttp.WriteJson(stream, 200, Json.Write(_selfInfo()));
                    return;
                case "register":
                    req.ReadBodyText(64 * 1024);
                    MiniHttp.WriteJson(stream, 200, Json.Write(_selfInfo()));
                    return;
                case "prepare-upload":
                    PrepareUpload(req, stream);
                    return;
                case "upload":
                    Upload(req, stream);
                    return;
                case "cancel":
                    lock (_lock)
                    {
                        if (_session != null && _session.Id == req.Q("sessionId")) _session = null;
                    }
                    MiniHttp.WriteEmpty(stream, 200);
                    return;
                default:
                    MiniHttp.WriteEmpty(stream, 404);
                    return;
            }
        }

        /// <summary>La app kiddo descarga un archivo que el PC le ofreció (con la clave de ese archivo).</summary>
        private void ServeOffered(HttpRequest req, Stream stream)
        {
            var store = Offers;
            var file = store == null ? null : store.Find(req.Q("offer"), req.Q("file"), req.Q("token"));
            if (file == null)
            {
                MiniHttp.WriteEmpty(stream, 403);
                return;
            }
            if (!File.Exists(file.LocalPath))
            {
                MiniHttp.WriteEmpty(stream, 404);
                return;
            }
            MiniHttp.WriteFile(stream, file.LocalPath);
            var h = OfferServed;
            if (h != null) h(file);
        }

        private void PrepareUpload(HttpRequest req, Stream stream)
        {
            Dictionary<string, object> body;
            try { body = Json.Read(req.ReadBodyText(4 * 1024 * 1024)); }
            catch { MiniHttp.WriteEmpty(stream, 400); return; }

            var info = Json.Obj(body, "info");
            var sender = new SenderInfo
            {
                Alias = Json.Str(info, "alias"),
                Fingerprint = Json.Str(info, "fingerprint"),
                DeviceModel = Json.Str(info, "deviceModel"),
                Ip = req.RemoteIp,
                Pin = req.Q("pin"),
            };

            var files = new List<IncomingFile>();
            var filesObj = Json.Obj(body, "files");
            foreach (var entry in filesObj)
            {
                var f = entry.Value as Dictionary<string, object>;
                if (f == null) continue;
                files.Add(new IncomingFile
                {
                    Id = Json.Str(f, "id") ?? entry.Key,
                    FileName = Json.Str(f, "fileName") ?? entry.Key,
                    FileType = Json.Str(f, "fileType") ?? "",
                    Size = Json.Long(f, "size"),
                    Sha256 = Json.Str(f, "sha256"),
                    Token = NewToken(),
                });
                // El texto llega como "preview" de un archivo text/plain.
                if (files[files.Count - 1].FileType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                    files[files.Count - 1].SavedPath = Json.Str(f, "preview");
            }
            if (files.Count == 0) { MiniHttp.WriteEmpty(stream, 400); return; }

            lock (_lock)
            {
                if (_session != null && DateTime.UtcNow - _session.LastActivity < SessionIdle)
                {
                    MiniHttp.WriteEmpty(stream, 409); // ya hay otro envío en curso
                    return;
                }
            }

            if (!ApproveSender(sender, files.Count))
            {
                MiniHttp.WriteEmpty(stream, 403);
                return;
            }

            // Solo texto: va directo, sin transferir archivos.
            if (files.All(f => f.FileType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && f.SavedPath != null))
            {
                var text = string.Join(Environment.NewLine, files.Select(f => f.SavedPath));
                var h = TextReceived;
                if (h != null) h(sender, text);
                MiniHttp.WriteEmpty(stream, 204);
                return;
            }
            foreach (var f in files) f.SavedPath = null;

            var session = new Session { Id = NewToken(), Sender = sender, Folder = ReceiveFolder() };
            foreach (var f in files) session.Files[f.Id] = f;
            lock (_lock) _session = session;

            var tokens = new Dictionary<string, object>();
            foreach (var f in files) tokens[f.Id] = f.Token;
            MiniHttp.WriteJson(stream, 200, Json.Write(new Dictionary<string, object>
            {
                { "sessionId", session.Id },
                { "files", tokens },
            }));
            Log.Info("Recibiendo " + files.Count + " archivo(s) de " + sender.DisplayName);
        }

        private void Upload(HttpRequest req, Stream stream)
        {
            Session session;
            IncomingFile file;
            lock (_lock)
            {
                session = _session;
                if (session == null || session.Id != req.Q("sessionId") ||
                    !session.Files.TryGetValue(req.Q("fileId") ?? "", out file) ||
                    file.Token != req.Q("token") || file.Done)
                {
                    MiniHttp.WriteEmpty(stream, 403);
                    return;
                }
                session.LastActivity = DateTime.UtcNow;
            }

            string final;
            try
            {
                final = SaveBody(req.Body, session.Folder, file, () => { lock (_lock) session.LastActivity = DateTime.UtcNow; });
            }
            catch (InvalidDataException ex)
            {
                Log.Error("Archivo dañado en el camino: " + file.FileName, ex);
                MiniHttp.WriteEmpty(stream, 422); // la huella no coincide
                return;
            }
            catch (Exception ex)
            {
                Log.Error("No se pudo guardar " + file.FileName, ex);
                MiniHttp.WriteEmpty(stream, 500);
                return;
            }

            bool complete;
            lock (_lock)
            {
                file.Done = true;
                file.SavedPath = final;
                complete = session.Files.Values.All(f => f.Done);
                if (complete && ReferenceEquals(_session, session)) _session = null;
            }
            MiniHttp.WriteEmpty(stream, 200);

            if (complete)
            {
                var saved = session.Files.Values.Select(f => f.SavedPath).ToList();
                Log.Info("Recibidos " + saved.Count + " archivo(s) de " + session.Sender.DisplayName);
                var h = Received;
                if (h != null) h(session.Sender, saved);
            }
        }

        /// <summary>Guarda el archivo en una ruta segura, sin pisar otro y verificando la huella si viene.</summary>
        private static string SaveBody(Stream body, string folder, IncomingFile file, Action touch)
        {
            var target = SafeTargetPath(folder, file.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var part = target + "." + NewToken().Substring(0, 8) + ".kiddo-part";
            try
            {
                return SaveBodyCore(body, target, part, file, touch);
            }
            catch
            {
                // Envío cortado o dañado: no dejar restos en la carpeta.
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                throw;
            }
        }

        private static string SaveBodyCore(Stream body, string target, string part, IncomingFile file, Action touch)
        {
            using (var sha = SHA256.Create())
            {
                using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buffer = new byte[1 << 16];
                    int n;
                    long total = 0;
                    var lastTouch = DateTime.UtcNow;
                    while ((n = body.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, n);
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        total += n;
                        // No aceptar más de lo anunciado (así nadie puede llenar el disco con un "archivo" sin fin).
                        if (file.Size > 0 && total > file.Size) throw new InvalidDataException("El archivo es más grande de lo anunciado");
                        if ((DateTime.UtcNow - lastTouch).TotalSeconds > 5) { touch(); lastTouch = DateTime.UtcNow; }
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                }

                if (!string.IsNullOrEmpty(file.Sha256))
                {
                    var actual = BitConverter.ToString(sha.Hash).Replace("-", "");
                    if (!actual.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(part);
                        throw new InvalidDataException("La huella del archivo no coincide; se descartó");
                    }
                }
            }

            target = UniquePath(target);
            File.Move(part, target);
            return target;
        }

        /// <summary>
        /// Convierte el nombre que manda el teléfono en una ruta dentro de la carpeta elegida.
        /// Bloquea trucos como "..\..\Windows\algo" y nombres no válidos en Windows.
        /// </summary>
        public static string SafeTargetPath(string folder, string fileName)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var parts = new List<string>();
            foreach (var raw in (fileName ?? "").Split('/', '\\'))
            {
                var p = new string(raw.Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
                if (p.Length == 0 || p == "." || p == "..") continue;
                var stem = Path.GetFileNameWithoutExtension(p).ToUpperInvariant();
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                    (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
                    p = "_" + p;
                if (p.Length > 120) p = p.Substring(0, 100) + Path.GetExtension(p);
                parts.Add(p);
            }
            if (parts.Count == 0) parts.Add("archivo");

            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts.ToArray())));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                full = Path.Combine(root, parts[parts.Count - 1]);
            return full;
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            var dir = Path.GetDirectoryName(path);
            var stem = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            for (int i = 1; ; i++)
            {
                var candidate = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (!File.Exists(candidate)) return candidate;
            }
        }

        private static string NewToken()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        public void Dispose()
        {
            _stopping = true;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }
    }

    /// <summary>Lectura y escritura de JSON con lo que trae .NET Framework.</summary>
    internal static class Json
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };

        public static Dictionary<string, object> Read(string json)
        {
            return Serializer.DeserializeObject(json) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static string Write(object value) => Serializer.Serialize(value);

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is Dictionary<string, object>
                ? (Dictionary<string, object>)v
                : new Dictionary<string, object>();
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : null;
        }

        public static long Long(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }

        public static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
        }
    }
}
