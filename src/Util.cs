using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace NetGrid
{
    public static class Util
    {
        [DllImport("kernel32.dll")] static extern int GetOEMCP();
        public static readonly Encoding Oem = Encoding.GetEncoding(GetOEMCP());

        public static string BaseDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        static string session;
        /// <summary>Pasta temporária da sessão. Guarda tráfego do cliente: é apagada ao sair.</summary>
        public static string Session
        {
            get
            {
                lock (Oem) if (session == null) { string d = Path.Combine(Path.GetTempPath(), "NetGrid-" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(d); session = d; }
                return session;
            }
        }
        public static void CleanupSession() { try { if (session != null) Directory.Delete(session, true); } catch { } }

        public static bool IsAdmin
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        public static string Sys(string exe) { return Path.Combine(Environment.SystemDirectory, exe); }

        public class Result { public int Code = -1; public string Out = "", Err = ""; public bool TimedOut; }

        public static Result Run(string exe, string args, int timeoutMs = 30000, Encoding enc = null, Action<string> onLine = null,
            CancellationToken ct = default(CancellationToken), Dictionary<string, string> env = null, bool keepOutput = true)
        {
            var r = new Result();
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = enc ?? Oem, StandardErrorEncoding = enc ?? Oem, WorkingDirectory = Session };
            if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
            using (var p = new Process { StartInfo = psi })
            {
                var so = new StringBuilder(); var se = new StringBuilder();
                p.OutputDataReceived += (s, e) => { if (e.Data == null) return; if (keepOutput) lock (so) so.AppendLine(e.Data); if (onLine != null) onLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data == null) return; lock (se) se.AppendLine(e.Data); };
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.StandardInput.Close();
                var sw = Stopwatch.StartNew(); bool exited;
                while (!(exited = p.WaitForExit(100)))
                {
                    if (ct.IsCancellationRequested || (timeoutMs > 0 && sw.ElapsedMilliseconds > timeoutMs)) { r.TimedOut = !ct.IsCancellationRequested; KillTree(p.Id); break; }
                }
                if (exited) { p.WaitForExit(); r.Code = p.ExitCode; } else p.WaitForExit(2000);
                lock (so) r.Out = so.ToString(); lock (se) r.Err = se.ToString();
            }
            ct.ThrowIfCancellationRequested();
            return r;
        }

        static void KillTree(int pid)
        {
            try { using (var k = Process.Start(new ProcessStartInfo(Sys("taskkill.exe"), "/PID " + pid + " /T /F") { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(5000); } catch { }
        }

        public static IEnumerable<ManagementObject> Wmi(string query, string scope = @"root\cimv2")
        {
            var list = new List<ManagementObject>();
            try
            {
                var opt = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(12), ReturnImmediately = true, Rewindable = false };
                using (var s = new ManagementObjectSearcher(new ManagementScope(@"\\.\" + scope), new ObjectQuery(query), opt))
                    foreach (ManagementObject o in s.Get()) list.Add(o);
            }
            catch { }
            return list;
        }
        public static string S(this ManagementBaseObject o, string p) { try { var v = o[p]; return v == null ? "" : v.ToString().Trim(); } catch { return ""; } }
        public static double D(this ManagementBaseObject o, string p) { try { var v = o[p]; return v == null ? 0 : Convert.ToDouble(v); } catch { return 0; } }

        public static double Epoch(DateTime utc) { return (utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }
        public static double Now { get { return Epoch(DateTime.UtcNow); } }

        public static string Bytes(double b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" }; int i = 0;
            while (b >= 1024 && i < 4) { b /= 1024; i++; }
            return b.ToString(i < 2 ? "0" : "0.0") + " " + u[i];
        }
        public static string Ms(double v) { return v < 10 ? v.ToString("0.0") + " ms" : v.ToString("0") + " ms"; }

        /// <summary>Abre um arquivo ou site no programa padrão. Pelo Explorer, para que ele não herde o modo administrador.</summary>
        public static void Open(string target) { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + target + "\"") { UseShellExecute = false }); }

        /// <returns>false quando o usuário recusa a permissão; o programa segue em modo limitado.</returns>
        public static bool RestartAsAdmin(params string[] args)
        {
            try { Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, string.Join(" ", args) + " --elevado") { UseShellExecute = true, Verb = "runas", WorkingDirectory = BaseDir }); return true; }
            catch { return false; }
        }
    }
}
