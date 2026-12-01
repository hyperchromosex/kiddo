using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Kiddo.Core
{
    /// <summary>
    /// Canal privado entre copias de kiddo. Si kiddo ya está abierto y lo vuelves a abrir
    /// (o usas "Enviar a mi teléfono"), la copia nueva le pasa el pedido a la que ya corre y se cierra.
    /// </summary>
    internal sealed class InstanceChannel : IDisposable
    {
        private static readonly string PipeName = "kiddo-" + Environment.UserName;
        private readonly Action<string, string> _onCommand;
        private Thread _thread;
        private volatile bool _stopping;

        /// <param name="onCommand">(comando, dato) — se llama en un hilo aparte.</param>
        public InstanceChannel(Action<string, string> onCommand)
        {
            _onCommand = onCommand;
        }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "kiddo-instance-channel" };
            _thread.Start();
        }

        private void Loop()
        {
            while (!_stopping)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte))
                    {
                        server.WaitForConnection();
                        using (var reader = new StreamReader(server, Encoding.UTF8))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                int tab = line.IndexOf('\t');
                                var cmd = tab >= 0 ? line.Substring(0, tab) : line;
                                var arg = tab >= 0 ? line.Substring(tab + 1) : "";
                                try { _onCommand(cmd, arg); } catch (Exception ex) { Log.Error("Comando " + cmd, ex); }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (_stopping) return;
                    Log.Info("Canal entre copias: " + ex.Message);
                    Thread.Sleep(300);
                }
            }
        }

        /// <summary>Manda comandos a la copia de kiddo que ya está abierta. Devuelve false si no respondió.</summary>
        public static bool Send(params string[] lines)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                    {
                        client.Connect(1000);
                        using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                        {
                            foreach (var l in lines) writer.WriteLine(l);
                        }
                        return true;
                    }
                }
                catch (TimeoutException) { }
                catch (IOException) { Thread.Sleep(150); } // otra copia está hablando: reintentar
            }
            return false;
        }

        public void Dispose()
        {
            _stopping = true;
            // Despierta al servidor que espera conexión para que termine.
            try
            {
                using (var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out)) c.Connect(200);
            }
            catch { }
        }
    }
}
