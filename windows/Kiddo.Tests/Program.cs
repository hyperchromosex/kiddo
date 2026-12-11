using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Kiddo.Core;
using Kiddo.Core.Transfer;

namespace Kiddo.Tests
{
    /// <summary>
    /// Pruebas sin librerías extra: cada prueba lanza una excepción si falla.
    /// Termina con código 0 si todo pasó.
    /// </summary>
    internal static class Program
    {
        private static int _failed;
        private static int _passed;

        // KIDDO_TEST_HTTP=1 prueba sin cifrado (para entornos sin el API de certificados de Windows).
        private static readonly bool PlainHttp = Environment.GetEnvironmentVariable("KIDDO_TEST_HTTP") == "1";

        private static int Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            Run("Nombres de archivo seguros", SafePaths);
            Run("Argumentos con comillas", Quoting);
            Run("Lista de teléfonos de adb", DeviceParsing);
            Run("Recibir archivos por HTTPS (LocalSend)", ReceiveFlow);
            Run("Recibir texto (LocalSend)", TextFlow);
            Run("Rechazar teléfono desconocido", RejectFlow);
            Run("Token falso no puede subir archivos", BadTokenFlow);
            Run("PIN de la app kiddo", PinMatch);
            Run("Cambio de token sin desconectar al teléfono", TokenTransition);
            Run("Detectar versión nueva en GitHub", UpdateParse);
            Run("IP del teléfono con Wi‑Fi normal y compartiendo datos", PhoneLanIp);
            Run("Enviar al teléfono por la app: descarga con clave", OfferDownload);
            Run("Enviar una carpeta por la app: nombres con subcarpetas", OfferFolder);
            Run("Archivo más grande de lo anunciado se rechaza y no deja restos", OversizeUpload);
            if (!PlainHttp)
            {
                Run("Enlace con la app: saludo y portapapeles", LinkFlow);
                Run("Enlace con la app: token inválido", LinkDenied);
                Run("Reabrir el puerto justo después de cerrar (reinicio/actualización)", LinkReopen);
                Run("Los programas que abre kiddo no se quedan con sus puertos", NoSocketInheritance);
            }

            Console.WriteLine();
            Console.WriteLine(_passed + " pasaron, " + _failed + " fallaron");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("OK    " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FALLA " + name + ": " + ex);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        // ------------------------------------------------------------------ pruebas

        private static void SafePaths()
        {
            var root = Path.Combine(Path.GetTempPath(), "kiddo-safe");
            Func<string, string> rel = name => LocalSendServer.SafeTargetPath(root, name).Substring(root.Length + 1);

            Assert(rel("foto.jpg") == "foto.jpg", "nombre normal");
            Assert(rel("../../Windows/evil.exe") == Path.Combine("Windows", "evil.exe"), "no debe salir de la carpeta: " + rel("../../Windows/evil.exe"));
            Assert(rel("..\\..\\x.txt") == "x.txt", "barras invertidas");
            Assert(rel("CON.txt") == "_CON.txt", "nombre reservado de Windows");
            Assert(rel("a:b*c?.txt") == "a_b_c_.txt", "caracteres inválidos: " + rel("a:b*c?.txt"));
            Assert(rel("") == "archivo", "nombre vacío");
            Assert(rel("carpeta/sub/f.png") == Path.Combine("carpeta", "sub", "f.png"), "subcarpetas");
        }

        private static void Quoting()
        {
            var s = ProcessRunner.JoinArgs(new[] { "push", "C:\\Mis fotos\\a.jpg", "/sdcard/Download/kiddo/" });
            Assert(s == "push \"C:\\Mis fotos\\a.jpg\" /sdcard/Download/kiddo/", s);
            Assert(PhoneSender.ShellQuote("it's") == "'it'\\''s'", PhoneSender.ShellQuote("it's"));
        }

        private static void DeviceParsing()
        {
            var list = Adb.ParseDevices("192.168.1.5:5555\tdevice\nZY22\tunauthorized\n");
            Assert(list.Count == 2, "dos teléfonos");
            Assert(list[0].IsWifi && list[0].IsReady, "Wi‑Fi listo");
            Assert(!list[1].IsWifi && !list[1].IsReady, "cable sin permiso");
        }

        private static LocalSendServer StartServer(string folder, bool approve, Action<IList<string>> onFiles = null, Action<string> onText = null)
        {
            var cert = PlainHttp ? null : TlsIdentity.LoadOrCreate();
            var server = new LocalSendServer(cert, () => new Dictionary<string, object> { { "alias", "kiddo-test" } })
            {
                ApproveSender = (s, n) => approve,
                ReceiveFolder = () => folder,
            };
            if (onFiles != null) server.Received += (s, f) => onFiles(f);
            if (onText != null) server.TextReceived += (s, t) => onText(t);
            server.Start(0); // puerto libre cualquiera
            return server;
        }

        private static void ReceiveFlow()
        {
            var folder = NewTempFolder();
            IList<string> received = null;
            using (var server = StartServer(folder, true, f => received = f))
            {
                var info = Json.Read(Call(server.Port, "GET", "info", null, null).Body);
                Assert(Json.Str(info, "alias") == "kiddo-test", "info");

                var content = Encoding.UTF8.GetBytes("hola desde el teléfono " + Guid.NewGuid());
                string sha;
                using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(content)).Replace("-", "").ToLowerInvariant();

                var prepare = Json.Write(new Dictionary<string, object>
                {
                    { "info", new Dictionary<string, object> { { "alias", "Moto" }, { "fingerprint", "abc" } } },
                    { "files", new Dictionary<string, object>
                        {
                            { "f1", new Dictionary<string, object> { { "id", "f1" }, { "fileName", "nota.txt" }, { "size", content.Length }, { "fileType", "application/octet-stream" }, { "sha256", sha } } },
                            { "f2", new Dictionary<string, object> { { "id", "f2" }, { "fileName", "../escape.bin" }, { "size", 3 }, { "fileType", "application/octet-stream" } } },
                        }
                    },
                });
                var r = Call(server.Port, "POST", "prepare-upload", null, Encoding.UTF8.GetBytes(prepare));
                Assert(r.Status == 200, "prepare-upload debe aceptar: " + r.Status);
                var body = Json.Read(r.Body);
                var session = Json.Str(body, "sessionId");
                var tokens = Json.Obj(body, "files");

                var up1 = Call(server.Port, "POST", "upload", "sessionId=" + session + "&fileId=f1&token=" + Json.Str(tokens, "f1"), content);
                Assert(up1.Status == 200, "upload f1: " + up1.Status);
                Assert(received == null, "aún falta un archivo");
                var up2 = Call(server.Port, "POST", "upload", "sessionId=" + session + "&fileId=f2&token=" + Json.Str(tokens, "f2"), new byte[] { 1, 2, 3 });
                Assert(up2.Status == 200, "upload f2: " + up2.Status);

                // El aviso de "llegaron" se dispara justo después de responderle al teléfono.
                for (int i = 0; i < 40 && received == null; i++) System.Threading.Thread.Sleep(50);
                Assert(received != null && received.Count == 2, "se esperaban 2 archivos recibidos");
                var saved = File.ReadAllBytes(Path.Combine(folder, "nota.txt"));
                Assert(Convert.ToBase64String(saved) == Convert.ToBase64String(content), "contenido distinto");
                Assert(File.Exists(Path.Combine(folder, "escape.bin")), "el nombre con ../ debe quedar dentro de la carpeta");
            }
        }

        private static void TextFlow()
        {
            string text = null;
            using (var server = StartServer(NewTempFolder(), true, null, t => text = t))
            {
                var prepare = Json.Write(new Dictionary<string, object>
                {
                    { "info", new Dictionary<string, object> { { "alias", "Moto" } } },
                    { "files", new Dictionary<string, object>
                        {
                            { "t1", new Dictionary<string, object> { { "id", "t1" }, { "fileName", "t.txt" }, { "size", 4 }, { "fileType", "text/plain" }, { "preview", "hola" } } },
                        }
                    },
                });
                var r = Call(server.Port, "POST", "prepare-upload", null, Encoding.UTF8.GetBytes(prepare));
                Assert(r.Status == 204, "texto debe responder 204: " + r.Status);
                Assert(text == "hola", "texto recibido");
            }
        }

        private static void RejectFlow()
        {
            using (var server = StartServer(NewTempFolder(), false))
            {
                var prepare = "{\"info\":{\"alias\":\"Desconocido\"},\"files\":{\"a\":{\"id\":\"a\",\"fileName\":\"a.bin\",\"size\":1,\"fileType\":\"x\"}}}";
                var r = Call(server.Port, "POST", "prepare-upload", null, Encoding.UTF8.GetBytes(prepare));
                Assert(r.Status == 403, "debe rechazar: " + r.Status);
            }
        }

        private static void BadTokenFlow()
        {
            using (var server = StartServer(NewTempFolder(), true))
            {
                var prepare = "{\"info\":{\"alias\":\"Moto\"},\"files\":{\"a\":{\"id\":\"a\",\"fileName\":\"a.bin\",\"size\":1,\"fileType\":\"x\"}}}";
                var body = Json.Read(Call(server.Port, "POST", "prepare-upload", null, Encoding.UTF8.GetBytes(prepare)).Body);
                var session = Json.Str(body, "sessionId");
                var r = Call(server.Port, "POST", "upload", "sessionId=" + session + "&fileId=a&token=falso", new byte[] { 9 });
                Assert(r.Status == 403, "token falso debe dar 403: " + r.Status);
            }
        }

        private static void UpdateParse()
        {
            var json = "{\"tag_name\":\"v0.4.0\",\"assets\":[" +
                "{\"name\":\"kiddo.apk\",\"browser_download_url\":\"https://x/kiddo.apk\",\"size\":1}," +
                "{\"name\":\"kiddo-v0.4.0-windows.zip\",\"browser_download_url\":\"https://x/k.zip\",\"size\":123,\"digest\":\"sha256:ABCD\"}]}";
            var u = Updater.Parse(json, new Version(0, 3, 3, 0));
            Assert(u != null && u.Tag == "v0.4.0" && u.ZipUrl == "https://x/k.zip" && u.Sha256 == "ABCD" && u.Size == 123, "debe encontrar el .zip de Windows");
            Assert(Updater.Parse(json, new Version(0, 4, 0, 0)) == null, "misma versión: nada que actualizar");
            Assert(Updater.Parse(json, new Version(0, 5, 0, 0)) == null, "versión más vieja: nada que actualizar");
        }

        private static Response Get(int port, string pathAndQuery, out byte[] bytes)
        {
            bytes = null;
            var req = (HttpWebRequest)WebRequest.Create((PlainHttp ? "http" : "https") + "://127.0.0.1:" + port + pathAndQuery);
            req.Timeout = 15000;
            req.ServerCertificateValidationCallback = (s, c, ch, e) => true;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var ms = new MemoryStream())
                {
                    resp.GetResponseStream().CopyTo(ms);
                    bytes = ms.ToArray();
                    return new Response { Status = (int)resp.StatusCode };
                }
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse)
            {
                using (var resp = (HttpWebResponse)ex.Response) return new Response { Status = (int)resp.StatusCode };
            }
        }

        private static void OfferDownload()
        {
            var folder = NewTempFolder();
            var path = Path.Combine(folder, "foto.jpg");
            var content = new byte[300000];
            new Random(7).NextBytes(content);
            File.WriteAllBytes(path, content);

            var store = new OfferStore();
            var offer = store.Create(new[] { path }, TimeSpan.FromMinutes(5));
            Assert(offer != null && offer.Files.Count == 1 && offer.Files[0].Name == "foto.jpg" && offer.Files[0].Size == content.Length, "oferta");
            var f = offer.Files[0];
            OfferFile served = null;
            using (var server = StartServer(NewTempFolder(), false))
            {
                server.Offers = store;
                server.OfferServed += x => served = x;
                byte[] got;
                var ok = Get(server.Port, "/kiddo/v1/download?offer=" + offer.Id + "&file=" + f.Id + "&token=" + f.Token, out got);
                Assert(ok.Status == 200 && got != null && Convert.ToBase64String(got) == Convert.ToBase64String(content), "descarga correcta: " + ok.Status);
                for (int i = 0; i < 40 && served == null; i++) System.Threading.Thread.Sleep(25);
                Assert(served != null && served.Id == f.Id, "aviso de entregado");

                Assert(Get(server.Port, "/kiddo/v1/download?offer=" + offer.Id + "&file=" + f.Id + "&token=" + new string('0', 32), out got).Status == 403, "clave falsa");
                Assert(Get(server.Port, "/kiddo/v1/download?offer=otro&file=" + f.Id + "&token=" + f.Token, out got).Status == 403, "envío falso");
                store.Remove(offer.Id);
                Assert(Get(server.Port, "/kiddo/v1/download?offer=" + offer.Id + "&file=" + f.Id + "&token=" + f.Token, out got).Status == 403, "terminado: ya no se puede descargar");
            }
            var expired = store.Create(new[] { path }, TimeSpan.FromMilliseconds(-1));
            Assert(store.Find(expired.Id, expired.Files[0].Id, expired.Files[0].Token) == null, "vencido");
        }

        private static void OfferFolder()
        {
            var root = NewTempFolder();
            var dir = Path.Combine(root, "Vacaciones");
            Directory.CreateDirectory(Path.Combine(dir, "Día 1"));
            File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "Día 1", "b.txt"), "bb");
            var offer = new OfferStore().Create(new[] { dir + "\\" }, TimeSpan.FromMinutes(5));
            var names = new List<string>();
            foreach (var f in offer.Files) names.Add(f.Name);
            Assert(names.Count == 2 && names.Contains("Vacaciones/a.txt") && names.Contains("Vacaciones/Día 1/b.txt"), "nombres: " + string.Join(", ", names));
            Assert(new OfferStore().Create(new[] { Path.Combine(root, "no-existe.txt") }, TimeSpan.FromMinutes(5)) == null, "nada que enviar");
        }

        private static void OversizeUpload()
        {
            var folder = NewTempFolder();
            using (var server = StartServer(folder, true))
            {
                var prepare = "{\"info\":{\"alias\":\"Moto\"},\"files\":{\"a\":{\"id\":\"a\",\"fileName\":\"a.bin\",\"size\":4,\"fileType\":\"x\"}}}";
                var body = Json.Read(Call(server.Port, "POST", "prepare-upload", null, Encoding.UTF8.GetBytes(prepare)).Body);
                var r = Call(server.Port, "POST", "upload", "sessionId=" + Json.Str(body, "sessionId") + "&fileId=a&token=" + Json.Str(Json.Obj(body, "files"), "a"), new byte[100]);
                Assert(r.Status == 422, "debe rechazar: " + r.Status);
                Assert(Directory.GetFiles(folder).Length == 0, "no debe quedar nada: " + string.Join(", ", Directory.GetFiles(folder)));
            }
        }

        private static void PhoneLanIp()
        {
            var pc = new List<IPAddress> { IPAddress.Parse("192.168.1.40"), IPAddress.Parse("172.20.0.1") };
            // Wi‑Fi de la casa
            var home = "1: lo    inet 127.0.0.1/8 scope host lo\n" +
                       "14: rmnet_data0    inet 10.145.3.9/30 scope global rmnet_data0\n" +
                       "30: wlan0    inet 192.168.1.23/24 brd 192.168.1.255 scope global wlan0\n";
            Assert(Kiddo.Core.Adb.ChooseLanIp(home, pc) == "192.168.1.23", "wifi de la casa");
            // El teléfono comparte datos (zona Wi‑Fi en "ap0"); el PC tiene 192.168.43.120
            var hotspot = "1: lo    inet 127.0.0.1/8 scope host lo\n" +
                          "14: rmnet_data0    inet 10.145.3.9/30 scope global rmnet_data0\n" +
                          "31: ap0    inet 192.168.43.1/24 brd 192.168.43.255 scope global ap0\n";
            Assert(Kiddo.Core.Adb.ChooseLanIp(hotspot, new List<IPAddress> { IPAddress.Parse("192.168.43.120") }) == "192.168.43.1", "zona Wi‑Fi");
            // Compartiendo por cable USB
            var usb = "14: rmnet_data0    inet 10.0.0.2/30 scope global rmnet_data0\n" +
                      "40: rndis0    inet 192.168.42.129/24 scope global rndis0\n";
            Assert(Kiddo.Core.Adb.ChooseLanIp(usb, new List<IPAddress> { IPAddress.Parse("192.168.42.50") }) == "192.168.42.129", "cable USB");
            // Solo datos móviles: ninguna
            Assert(Kiddo.Core.Adb.ChooseLanIp("14: rmnet_data0    inet 10.0.0.2/30 scope global rmnet_data0\n", pc) == null, "solo datos");
        }

        private static void TokenTransition()
        {
            var st = new Settings
            {
                LinkTokenHash = Kiddo.Core.Link.PhoneApp.HashToken("nuevo"),
                PreviousLinkTokenHash = Kiddo.Core.Link.PhoneApp.HashToken("viejo"),
            };
            Assert(Kiddo.Core.Link.PhoneApp.TokenValid("viejo", st), "el anterior vale mientras llega el nuevo");
            Assert(Kiddo.Core.Link.PhoneApp.TokenValid("nuevo", st), "el nuevo vale");
            Assert(st.PreviousLinkTokenHash == "", "al usar el nuevo, el anterior se borra");
            Assert(!Kiddo.Core.Link.PhoneApp.TokenValid("viejo", st), "después el anterior ya no vale");
            Assert(!Kiddo.Core.Link.PhoneApp.TokenValid("otro", st), "uno cualquiera no vale");
        }

        private static void PinMatch()
        {
            var hash = Kiddo.Core.Link.PhoneApp.HashToken("abc123");
            Assert(Kiddo.Core.Link.PhoneApp.TokenMatches("abc123", hash), "el token correcto debe coincidir");
            Assert(!Kiddo.Core.Link.PhoneApp.TokenMatches("abc124", hash), "otro token no debe coincidir");
            Assert(!Kiddo.Core.Link.PhoneApp.TokenMatches("", hash), "vacío no debe coincidir");
            Assert(!Kiddo.Core.Link.PhoneApp.TokenMatches("abc123", ""), "sin emparejar no debe coincidir");
        }

        private static Kiddo.Core.Link.LinkServer StartLink(out System.Security.Cryptography.X509Certificates.X509Certificate2 cert)
        {
            cert = TlsIdentity.LoadOrCreate();
            var link = new Kiddo.Core.Link.LinkServer(cert, TlsIdentity.Fingerprint(cert), t => t == "secreto");
            link.Start(0);
            return link;
        }

        private static System.Net.Security.SslStream ConnectLink(int port, out System.Net.Sockets.TcpClient tcp)
        {
            tcp = new System.Net.Sockets.TcpClient("127.0.0.1", port);
            var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false, (s, c, ch, e) => true);
            ssl.AuthenticateAsClient("kiddo");
            ssl.ReadTimeout = 10000;
            return ssl;
        }

        private static void WriteLine(Stream s, string line)
        {
            var b = Encoding.UTF8.GetBytes(line + "\n");
            s.Write(b, 0, b.Length);
            s.Flush();
        }

        private static string ReadLine(Stream s)
        {
            var ms = new MemoryStream();
            int c;
            while ((c = s.ReadByte()) >= 0 && c != '\n') ms.WriteByte((byte)c);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static void LinkFlow()
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            using (var link = StartLink(out cert))
            {
                string clip = null, phone = null;
                link.Connected += n => phone = n;
                link.ClipReceived += t => clip = t;

                System.Net.Sockets.TcpClient tcp;
                using (var ssl = ConnectLink(link.Port, out tcp))
                using (tcp)
                {
                    WriteLine(ssl, "{\"t\":\"hello\",\"token\":\"secreto\",\"name\":\"Moto\"}");
                    Assert(ReadLine(ssl).Contains("welcome"), "debe dar la bienvenida");
                    for (int i = 0; i < 40 && (!link.IsConnected || phone == null); i++) System.Threading.Thread.Sleep(25);
                    Assert(link.IsConnected && phone == "Moto", "debe quedar conectado");

                    WriteLine(ssl, "{\"t\":\"clip\",\"text\":\"hola PC\"}");
                    WriteLine(ssl, "{\"t\":\"ping\"}");
                    Assert(ReadLine(ssl).Contains("pong"), "debe responder pong");
                    for (int i = 0; i < 40 && clip == null; i++) System.Threading.Thread.Sleep(25);
                    Assert(clip == "hola PC", "portapapeles del teléfono");

                    link.SendClip("hola teléfono");
                    var line = ReadLine(ssl);
                    Assert(line.Contains("clip") && Json.Str(Json.Read(line), "text") == "hola teléfono", "portapapeles del PC: " + line);
                }
                for (int i = 0; i < 40 && link.IsConnected; i++) System.Threading.Thread.Sleep(25);
                Assert(!link.IsConnected, "debe notar la desconexión");
            }
        }

        private static void LinkReopen()
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            int port;
            using (var link = StartLink(out cert))
            {
                port = link.Port;
                // Una conexión que el servidor cierra deja el puerto en TIME_WAIT.
                System.Net.Sockets.TcpClient tcp;
                using (var ssl = ConnectLink(port, out tcp))
                using (tcp)
                {
                    WriteLine(ssl, "{\"t\":\"hello\",\"token\":\"falso\"}");
                    ReadLine(ssl);
                }
            }
            var again = new Kiddo.Core.Link.LinkServer(cert, TlsIdentity.Fingerprint(cert), t => true);
            try { again.Start(port); }
            finally { again.Dispose(); }
        }

        private static void NoSocketInheritance()
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            int port;
            System.Diagnostics.Process child;
            using (var link = StartLink(out cert))
            {
                port = link.Port;
                // Igual que kiddo abre adb: proceso hijo con salida redirigida (hereda manejadores).
                child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 8 127.0.0.1")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                });
            }
            try
            {
                var again = new Kiddo.Core.Link.LinkServer(cert, TlsIdentity.Fingerprint(cert), t => true);
                try { again.Start(port); }
                finally { again.Dispose(); }
            }
            finally
            {
                try { child.Kill(); } catch { }
            }
        }

        private static void LinkDenied()
        {
            System.Security.Cryptography.X509Certificates.X509Certificate2 cert;
            using (var link = StartLink(out cert))
            {
                System.Net.Sockets.TcpClient tcp;
                using (var ssl = ConnectLink(link.Port, out tcp))
                using (tcp)
                {
                    WriteLine(ssl, "{\"t\":\"hello\",\"token\":\"falso\"}");
                    Assert(ReadLine(ssl).Contains("denied"), "debe rechazar");
                    Assert(!link.IsConnected, "no debe quedar conectado");
                }
            }
        }

        // ------------------------------------------------------------------ ayudas

        private sealed class Response
        {
            public int Status;
            public string Body = "";
        }

        private static Response Call(int port, string method, string action, string query, byte[] body)
        {
            var url = (PlainHttp ? "http" : "https") + "://127.0.0.1:" + port + "/api/localsend/v2/" + action + (query != null ? "?" + query : "");
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 15000;
            req.ServerCertificateValidationCallback = (s, c, ch, e) => true; // certificado propio de kiddo
            if (body != null)
            {
                req.ContentType = "application/json";
                req.ContentLength = body.Length;
                using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
            }
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return new Response { Status = (int)resp.StatusCode, Body = reader.ReadToEnd() };
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse)
            {
                using (var resp = (HttpWebResponse)ex.Response)
                    return new Response { Status = (int)resp.StatusCode };
            }
        }

        private static string NewTempFolder()
        {
            var dir = Path.Combine(Path.GetTempPath(), "kiddo-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
