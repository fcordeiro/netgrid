using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NetGrid
{
    public static class Games
    {
        static Dictionary<string, object> Config()
        {
            var js = new JavaScriptSerializer();
            // jogos.json ao lado do programa permite ao técnico ajustar a lista sem recompilar.
            string ext = Path.Combine(Util.BaseDir, "jogos.json");
            try { if (File.Exists(ext)) return (Dictionary<string, object>)js.DeserializeObject(File.ReadAllText(ext)); } catch { }
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("jogos.json"))) return (Dictionary<string, object>)js.DeserializeObject(r.ReadToEnd());
        }
        static EndpointResult Parse(string s) { var p = s.Split(new[] { ':' }, 3); return new EndpointResult { Host = p[0], Port = int.Parse(p[1]), Role = p.Length > 2 ? p[2] : "" }; }

        static void Test(EndpointResult e)
        {
            try
            {
                var sw = Stopwatch.StartNew(); var t = Dns.GetHostAddressesAsync(e.Host);
                if (!t.Wait(5000)) { e.Error = "DNS sem resposta"; return; }
                e.DnsMs = sw.Elapsed.TotalMilliseconds; var ip = t.Result.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? t.Result.First(); e.Ip = ip.ToString();
                double best = -1; string err = null; int fail = 0;
                for (int i = 0; i < 3 && fail < 2; i++) { string er; double ms = NetTests.TcpMs(ip, e.Port, 3000, out er); if (ms < 0) { fail++; err = er; } else if (best < 0 || ms < best) best = ms; }
                e.Ok = best >= 0; e.TcpMs = Math.Max(0, best); if (!e.Ok) e.Error = err;
            }
            catch { e.Error = "nome não encontrado no DNS"; }
        }

        public static void Run(Report r, Action<string> say, CancellationToken ct)
        {
            var cfg = Config(); var eps = new List<EndpointResult>();
            foreach (Dictionary<string, object> s in (IEnumerable)cfg["servicos"])
            {
                var sv = new ServiceResult { Name = (string)s["nome"], StatusUrl = (string)s["status"], Ports = (string)s["portas"] };
                foreach (string h in (IEnumerable)s["hosts"]) sv.Endpoints.Add(Parse(h)); r.Services.Add(sv); eps.AddRange(sv.Endpoints);
            }
            foreach (string h in (IEnumerable)cfg["regioes"]) r.Regions.Add(Parse(h)); eps.AddRange(r.Regions);
            int done = 0;
            Task.WaitAll(Enumerable.Range(0, 6).Select(k => Task.Factory.StartNew(() =>
            {
                for (int i = k; i < eps.Count && !ct.IsCancellationRequested; i += 6) { Test(eps[i]); say(string.Format("{0} de {1} servidores testados", Interlocked.Increment(ref done), eps.Count)); }
            }, TaskCreationOptions.LongRunning)).ToArray());
            ct.ThrowIfCancellationRequested();
            foreach (var s in r.Services)
            {
                int ok = s.Endpoints.Count(e => e.Ok); s.Status = ok == s.Endpoints.Count ? "Conectado" : ok == 0 ? "Sem conexão" : "Parcial";
                s.BestMs = ok == 0 ? 0 : s.Endpoints.Where(e => e.Ok).Min(e => e.TcpMs);
            }
        }
    }

    public static class Ports
    {
        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr t, ref int size, bool order, int af, int cls, int res);

        /// <summary>Linhas (porta local, PID, estado, endereço) para IPv4 e IPv6.</summary>
        static IEnumerable<Tuple<int, int, int, string>> Rows()
        {
            var res = new List<Tuple<int, int, int, string>>();
            foreach (int af in new[] { 2, 23 })
            {
                int sz = 0; GetExtendedTcpTable(IntPtr.Zero, ref sz, false, af, 5, 0); sz += 4096; var p = Marshal.AllocHGlobal(sz);
                try
                {
                    if (GetExtendedTcpTable(p, ref sz, false, af, 5, 0) != 0) continue;
                    int n = Marshal.ReadInt32(p), row = af == 2 ? 24 : 56;
                    for (int i = 0; i < n; i++)
                    {
                        var q = IntPtr.Add(p, 4 + i * row); int po = af == 2 ? 8 : 20, st = af == 2 ? 0 : 48, pid = af == 2 ? 20 : 52;
                        var ab = new byte[af == 2 ? 4 : 16]; Marshal.Copy(IntPtr.Add(q, af == 2 ? 4 : 0), ab, 0, ab.Length);
                        int port = Marshal.ReadByte(q, po) << 8 | Marshal.ReadByte(q, po + 1); res.Add(Tuple.Create(port, Marshal.ReadInt32(q, pid), Marshal.ReadInt32(q, st), new IPAddress(ab).ToString()));
                    }
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            return res;
        }
        internal static string Pname(int pid) { try { return pid == 4 ? "Sistema (Windows)" : pid == 0 ? "" : Process.GetProcessById(pid).ProcessName; } catch { return "PID " + pid; } }

        /// <summary>Porta local e PID de cada conexão existente agora, sem as portas em espera.</summary>
        internal static IEnumerable<Tuple<int, int>> Owners() { return Rows().Where(r => r.Item3 != 2 && r.Item2 > 0).Select(r => Tuple.Create(r.Item1, r.Item2)).Distinct(); }

        [DllImport("iphlpapi.dll")] static extern int GetExtendedUdpTable(IntPtr t, ref int size, bool order, int af, int cls, int res);
        /// <summary>Porta local e PID de cada programa que usa UDP agora (jogos, chamadas, vídeo).</summary>
        internal static IEnumerable<Tuple<int, int>> UdpOwners()
        {
            var o = new List<Tuple<int, int>>(); foreach (int af in new[] { 2, 23 })
            {
                int sz = 0; GetExtendedUdpTable(IntPtr.Zero, ref sz, false, af, 1, 0); sz += 4096; var p = Marshal.AllocHGlobal(sz);
                try { if (GetExtendedUdpTable(p, ref sz, false, af, 1, 0) != 0) continue; int n = Marshal.ReadInt32(p), row = af == 2 ? 12 : 28; for (int i = 0; i < n; i++) { var q = IntPtr.Add(p, 4 + i * row); int po = af == 2 ? 4 : 20, pid = Marshal.ReadInt32(q, af == 2 ? 8 : 24); if (pid > 0) o.Add(Tuple.Create(Marshal.ReadByte(q, po) << 8 | Marshal.ReadByte(q, po + 1), pid)); } } finally { Marshal.FreeHGlobal(p); }
            }
            return o.Distinct();
        }

        /// <summary>Acumula porta local → processo enquanto a captura roda.</summary>
        public static void Snapshot(IDictionary<int, string> map) { foreach (var r in Rows()) if (r.Item3 != 2 && r.Item2 > 0) { string cur; if (!map.TryGetValue(r.Item1, out cur)) map[r.Item1] = Pname(r.Item2); } }

        static readonly Dictionary<int, string> Known = new Dictionary<int, string> { { 21, "FTP: transfere arquivos sem criptografia" }, { 23, "Telnet: acesso remoto sem criptografia" }, { 22, "SSH: acesso remoto" }, { 80, "Servidor web" }, { 443, "Servidor web seguro" }, { 135, "RPC do Windows" }, { 139, "Compartilhamento de arquivos antigo" }, { 445, "Compartilhamento de arquivos do Windows" }, { 3389, "Área de Trabalho Remota" }, { 5900, "VNC: controle remoto" }, { 1433, "Banco SQL Server" }, { 3306, "Banco MySQL" }, { 5432, "Banco PostgreSQL" }, { 5040, "Serviço do Windows" }, { 5357, "Descoberta de dispositivos" }, { 7680, "Otimização de entrega do Windows Update" }, { 27036, "Steam: transmissão local" }, { 6881, "BitTorrent" }, { 7070, "AnyDesk" }, { 5938, "TeamViewer" }, { 32400, "Plex" } };
        static readonly int[] Risky = { 21, 23, 3389, 5900, 1433, 3306, 5432 };

        public static List<PortEntry> Listening()
        {
            return Rows().Where(r => r.Item3 == 2).GroupBy(r => new { r.Item1, r.Item2 }).Select(g =>
            {
                string note; Known.TryGetValue(g.Key.Item1, out note); bool ex = g.Any(x => !x.Item4.StartsWith("127.") && x.Item4 != "::1");
                return new PortEntry { Port = g.Key.Item1, Pid = g.Key.Item2, Proto = "TCP", Process = Pname(g.Key.Item2), Exposed = ex, Address = ex ? "Rede local" : "Só esta máquina", Note = note ?? (g.Key.Item1 >= 49152 ? "Porta dinâmica" : ""), Risky = ex && Risky.Contains(g.Key.Item1) };
            }).OrderByDescending(p => p.Risky).ThenByDescending(p => p.Exposed).ThenBy(p => p.Port).ToList();
        }
    }
}
