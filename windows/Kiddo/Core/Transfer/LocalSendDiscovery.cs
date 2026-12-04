using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Kiddo.Core.Transfer
{
    /// <summary>
    /// Hace que kiddo aparezca en la lista de equipos de la app LocalSend del teléfono.
    /// Usa el "grito" multicast de LocalSend en la red local (224.0.0.167, puerto 53317).
    /// </summary>
    internal sealed class LocalSendDiscovery : IDisposable
    {
        public static readonly IPAddress Group = IPAddress.Parse("224.0.0.167");
        public const int Port = 53317;

        private readonly Func<Dictionary<string, object>> _selfInfo;
        private readonly string _fingerprint;
        private UdpClient _udp;
        private Thread _thread;
        private volatile bool _stopping;
        private DateTime _lastReply = DateTime.MinValue;

        public LocalSendDiscovery(Func<Dictionary<string, object>> selfInfo, string fingerprint)
        {
            _selfInfo = selfInfo;
            _fingerprint = fingerprint;
        }

        public void Start()
        {
            _udp = new UdpClient { ExclusiveAddressUse = false };
            Native.NoInherit(_udp.Client);
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            JoinGroupOnAllInterfaces();

            _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "kiddo-discovery" };
            _thread.Start();

            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            Announce(true);
        }

        /// <summary>Avisa "aquí estoy" a todos los equipos LocalSend de la red.</summary>
        public void Announce(bool askForReplies)
        {
            var info = _selfInfo();
            info["announce"] = askForReplies;
            info["announcement"] = askForReplies; // nombre antiguo del mismo campo (protocolo v1)
            var bytes = Encoding.UTF8.GetBytes(Json.Write(info));

            foreach (var local in LocalIPv4Addresses())
            {
                try
                {
                    using (var sender = new UdpClient(new IPEndPoint(local, 0)))
                    {
                        Native.NoInherit(sender.Client);
                        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                        sender.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
                    }
                }
                catch (Exception ex)
                {
                    Log.Info("No se pudo anunciar en " + local + ": " + ex.Message);
                }
            }
        }

        private void ReceiveLoop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (!_stopping)
            {
                try
                {
                    var data = _udp.Receive(ref any);
                    var msg = Json.Read(Encoding.UTF8.GetString(data));
                    if (Json.Str(msg, "fingerprint") == _fingerprint) continue; // nuestro propio anuncio

                    bool wantsReply = Json.Bool(msg, "announce") || Json.Bool(msg, "announcement");
                    // Responder máximo una vez por segundo para no inundar la red.
                    if (wantsReply && (DateTime.UtcNow - _lastReply).TotalSeconds > 1)
                    {
                        _lastReply = DateTime.UtcNow;
                        var ip = any.Address;
                        var port = (int)Json.Long(msg, "port");
                        var protocol = Json.Str(msg, "protocol") ?? "https";
                        ThreadPool.QueueUserWorkItem(_ => Reply(ip, port > 0 ? port : Port, protocol));
                    }
                }
                catch (Exception ex)
                {
                    if (_stopping) return;
                    Log.Info("Descubrimiento: " + ex.Message);
                    Thread.Sleep(500);
                }
            }
        }

        /// <summary>
        /// Responde a quien preguntó "¿quién está?": primero directo por HTTP (como pide el
        /// protocolo de LocalSend) y, si no se puede, con un anuncio por multicast.
        /// </summary>
        private void Reply(IPAddress ip, int port, string protocol)
        {
            try
            {
                var url = (protocol == "http" ? "http" : "https") + "://" + ip + ":" + port + "/api/localsend/v2/register";
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                req.ContentType = "application/json";
                // El teléfono usa su propio certificado (no es de una autoridad): se acepta,
                // igual que hacen todas las apps LocalSend entre sí.
                req.ServerCertificateValidationCallback = (s, c, ch, e) => true;
                var body = Encoding.UTF8.GetBytes(Json.Write(_selfInfo()));
                req.ContentLength = body.Length;
                using (var rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
                using (req.GetResponse()) { }
            }
            catch
            {
                Announce(false);
            }
        }

        private void OnNetworkChanged(object sender, EventArgs e)
        {
            if (_stopping) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(2000); // esperar a que la red nueva tenga IP
                try
                {
                    JoinGroupOnAllInterfaces();
                    Announce(true);
                }
                catch (Exception ex) { Log.Info("Cambio de red: " + ex.Message); }
            });
        }

        private void JoinGroupOnAllInterfaces()
        {
            foreach (var local in LocalIPv4Addresses())
            {
                try { _udp.JoinMulticastGroup(Group, local); }
                catch { /* ya unido o interfaz sin multicast */ }
            }
        }

        /// <summary>IPs de las redes activas del PC (Wi‑Fi, cable), sin VPN ni adaptadores virtuales de bucle.</summary>
        public static List<IPAddress> LocalIPv4Addresses()
        {
            var list = new List<IPAddress>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                if (!ni.SupportsMulticast) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        list.Add(ua.Address);
                }
            }
            return list.Distinct().ToList();
        }

        public void Dispose()
        {
            _stopping = true;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            try { if (_udp != null) _udp.Close(); } catch { }
        }
    }
}
