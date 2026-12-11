using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Kiddo.Core.Transfer
{
    /// <summary>Una petición HTTP/1.1 recibida (solo lo que kiddo necesita).</summary>
    internal sealed class HttpRequest
    {
        public string Method = "";
        public string Path = "";
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string RemoteIp = "";
        /// <summary>El cuerpo de la petición (ya sin encabezados, con el tamaño correcto).</summary>
        public Stream Body = Stream.Null;

        public string Q(string key)
        {
            string v;
            return Query.TryGetValue(key, out v) ? v : null;
        }

        public string ReadBodyText(int maxBytes)
        {
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[8192];
                int n;
                while ((n = Body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > maxBytes) throw new InvalidDataException("Cuerpo demasiado grande");
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    /// <summary>
    /// Servidor HTTP mínimo: lee una petición y escribe una respuesta por conexión.
    /// Evita depender de HttpListener (que en Windows pide permisos de administrador para HTTPS).
    /// </summary>
    internal static class MiniHttp
    {
        private const int MaxHeaderBytes = 16 * 1024;

        public static HttpRequest ReadRequest(Stream stream, string remoteIp)
        {
            // 1) Encabezados, byte a byte hasta la línea vacía.
            var header = new MemoryStream();
            int matched = 0; // cuenta de "\r\n\r\n"
            var one = new byte[1];
            while (matched < 4)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return null;
                header.WriteByte(one[0]);
                if (header.Length > MaxHeaderBytes) throw new InvalidDataException("Encabezados demasiado grandes");
                byte b = one[0];
                if ((matched == 0 || matched == 2) && b == '\r') matched++;
                else if ((matched == 1 || matched == 3) && b == '\n') matched++;
                else matched = b == '\r' ? 1 : 0;
            }

            var lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) throw new InvalidDataException("Petición inválida");

            var req = new HttpRequest { Method = first[0].ToUpperInvariant(), RemoteIp = remoteIp };
            var target = first[1];
            int q = target.IndexOf('?');
            req.Path = Uri.UnescapeDataString(q >= 0 ? target.Substring(0, q) : target);
            if (q >= 0)
            {
                foreach (var pair in target.Substring(q + 1).Split('&'))
                {
                    if (pair.Length == 0) continue;
                    int eq = pair.IndexOf('=');
                    var k = Uri.UnescapeDataString((eq >= 0 ? pair.Substring(0, eq) : pair).Replace('+', ' '));
                    var v = eq >= 0 ? Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' ')) : "";
                    req.Query[k] = v;
                }
            }

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                req.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }

            // 2) Cuerpo: por tamaño fijo o "chunked".
            string te, cl;
            if (req.Headers.TryGetValue("Transfer-Encoding", out te) && te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                req.Body = new ChunkedReadStream(stream);
            }
            else if (req.Headers.TryGetValue("Content-Length", out cl))
            {
                long len;
                if (!long.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out len) || len < 0)
                    throw new InvalidDataException("Content-Length inválido");
                req.Body = new LimitedReadStream(stream, len);
            }
            return req;
        }

        public static void WriteJson(Stream stream, int status, string json)
        {
            Write(stream, status, "application/json", json == null ? new byte[0] : Encoding.UTF8.GetBytes(json));
        }

        public static void WriteEmpty(Stream stream, int status)
        {
            Write(stream, status, null, new byte[0]);
        }

        /// <summary>Responde con el contenido de un archivo (para que la app kiddo lo descargue).</summary>
        public static void WriteFile(Stream stream, string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            {
                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: " + file.Length + "\r\n" +
                    "Connection: close\r\n\r\n");
                stream.Write(head, 0, head.Length);
                file.CopyTo(stream, 1 << 16);
                stream.Flush();
            }
        }

        private static void Write(Stream stream, int status, string contentType, byte[] body)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
            if (contentType != null) sb.Append("Content-Type: ").Append(contentType).Append("; charset=utf-8\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            var head = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(head, 0, head.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 422: return "Unprocessable Entity";
                case 429: return "Too Many Requests";
                default: return "Error";
            }
        }

        /// <summary>Lee exactamente N bytes y luego dice "fin".</summary>
        private sealed class LimitedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _left;

            public LimitedReadStream(Stream inner, long length) { _inner = inner; _left = length; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_left <= 0) return 0;
                int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
                if (n <= 0) throw new IOException("La conexión se cortó antes de terminar");
                _left -= n;
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>Decodifica "Transfer-Encoding: chunked".</summary>
        private sealed class ChunkedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _chunkLeft;
            private bool _done;

            public ChunkedReadStream(Stream inner) { _inner = inner; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_done) return 0;
                if (_chunkLeft == 0)
                {
                    var line = ReadLine();
                    int semi = line.IndexOf(';');
                    if (semi >= 0) line = line.Substring(0, semi);
                    _chunkLeft = long.Parse(line.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    if (_chunkLeft == 0)
                    {
                        while (ReadLine().Length > 0) { } // encabezados finales
                        _done = true;
                        return 0;
                    }
                }
                int n = _inner.Read(buffer, offset, (int)Math.Min(count, _chunkLeft));
                if (n <= 0) throw new IOException("La conexión se cortó antes de terminar");
                _chunkLeft -= n;
                if (_chunkLeft == 0) ReadLine(); // \r\n tras cada bloque
                return n;
            }

            private string ReadLine()
            {
                var sb = new StringBuilder();
                while (true)
                {
                    int b = _inner.ReadByte();
                    if (b < 0) throw new IOException("La conexión se cortó");
                    if (b == '\n') break;
                    if (b != '\r') sb.Append((char)b);
                    if (sb.Length > 1024) throw new InvalidDataException("Línea demasiado larga");
                }
                return sb.ToString();
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
