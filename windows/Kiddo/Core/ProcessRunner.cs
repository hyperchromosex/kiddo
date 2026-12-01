using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace Kiddo.Core
{
    internal sealed class ProcessResult
    {
        public int ExitCode;
        public string Output = "";
        public string Error = "";
        public bool TimedOut;

        public bool Ok => !TimedOut && ExitCode == 0;
        public string AllText => (Output + "\n" + Error).Trim();
    }

    /// <summary>Ejecuta herramientas de consola (adb) sin abrir ventanas negras.</summary>
    internal static class ProcessRunner
    {
        /// <param name="captureOutput">
        /// false para comandos que dejan un proceso vivo en segundo plano (adb start-server):
        /// ese proceso heredaría la "tubería" de salida y la lectura nunca terminaría.
        /// </param>
        public static ProcessResult Run(string exe, IEnumerable<string> args, int timeoutMs, bool captureOutput = true)
        {
            var result = new ProcessResult();
            var psi = new ProcessStartInfo(exe, JoinArgs(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = captureOutput,
                RedirectStandardError = captureOutput,
            };
            if (captureOutput)
            {
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
            }

            try
            {
                using (var p = Process.Start(psi))
                {
                    var stdout = captureOutput ? p.StandardOutput.ReadToEndAsync() : null;
                    var stderr = captureOutput ? p.StandardError.ReadToEndAsync() : null;

                    if (!p.WaitForExit(timeoutMs))
                    {
                        result.TimedOut = true;
                        try { p.Kill(); } catch { }
                        p.WaitForExit(2000);
                    }
                    else
                    {
                        if (captureOutput) p.WaitForExit(); // termina de vaciar la salida
                        result.ExitCode = p.ExitCode;
                    }

                    if (stdout != null && stdout.Wait(2000)) result.Output = stdout.Result ?? "";
                    if (stderr != null && stderr.Wait(2000)) result.Error = stderr.Result ?? "";
                }
            }
            catch (Exception ex)
            {
                result.ExitCode = -1;
                result.Error = ex.Message;
            }
            return result;
        }

        /// <summary>Une argumentos con comillas donde hace falta (reglas de Windows).</summary>
        public static string JoinArgs(IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(a));
            }
            return sb.ToString();
        }

        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            bool needs = false;
            foreach (char c in arg)
            {
                if (char.IsWhiteSpace(c) || c == '"') { needs = true; break; }
            }
            if (!needs) return arg;

            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(c);
                }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
