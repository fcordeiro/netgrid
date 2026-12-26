using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NetGrid
{
    /// <summary>Captura com o pktmon do próprio Windows: nenhum driver é instalado na máquina do cliente.</summary>
    public class Capture : IDisposable
    {
        // Com 512 bytes por pacote o log circular dava a volta em conexões rápidas e apagava o começo da captura.
        const int SnapLen = 256, MaxMb = 768;
        readonly string etl = Path.Combine(Util.Session, "captura.etl"), raw = Path.Combine(Util.Session, "bruta.pcapng");
        bool active; string comp; Timer portTimer; Stopwatch clock;
        public readonly ConcurrentDictionary<int, string> Procs = new ConcurrentDictionary<int, string>();
        public string Error, Method;

        static string Pktmon { get { return Util.Sys("pktmon.exe"); } }
        static Util.Result P(string args, int t = 60000) { return Util.Run(Pktmon, args, t, Encoding.UTF8); }

        public static string Unavailable()
        {
            if (!Util.IsAdmin) return "O programa está sem permissão de administrador, necessária para capturar pacotes.";
            if (!File.Exists(Pktmon)) return "Este Windows não tem o capturador nativo (pktmon), presente a partir do Windows 10 versão 2004.";
            if (!Tshark.Available) return "A pasta \"wireshark\" não foi encontrada ao lado do programa. Extraia o pacote completo.";
            return null;
        }

        /// <summary>Id do componente pktmon da placa. O texto da saída é traduzido, então só o JSON e a chave "ifIndex" servem.</summary>
        static string Component(int ifIndex)
        {
            foreach (var cmd in new[] { "list --json", "comp list --json" })
                try
                {
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; var root = js.DeserializeObject(P(cmd, 15000).Out) as IEnumerable; if (root == null) continue;
                    foreach (Dictionary<string, object> g in root) foreach (Dictionary<string, object> c in (IEnumerable)g["Components"])
                        foreach (Dictionary<string, object> p in (IEnumerable)c["Properties"])
                            if ((string)p["Name"] == "ifIndex" && Convert.ToString(p["Value"]) == ifIndex.ToString()) return Convert.ToString(c["Id"]);
                }
                catch { }
            return null;
        }

        public bool Start(int ifIndex)
        {
            string id = comp = Component(ifIndex), f = " \"" + etl + "\"";
            var tries = new List<string>();
            if (id != null) tries.Add("start --capture --comp " + id + " --pkt-size " + SnapLen + " --file-size " + MaxMb + " --file-name" + f);
            tries.Add("start --capture --comp nics --pkt-size " + SnapLen + " --file-size " + MaxMb + " --file-name" + f);
            // Sintaxe das versões 2004 a 22H2 do Windows 10.
            if (id != null) tries.Add("start --etw -c " + id + " -p " + SnapLen + " -s " + MaxMb + " -f" + f);
            tries.Add("start --etw -p " + SnapLen + " -s " + MaxMb + " -f" + f);
            for (int round = 0; round < 2; round++)
            {
                foreach (var t in tries)
                {
                    var r = P(t, 15000); if (r.Code != 0) { Error = (r.Out + r.Err).Trim(); continue; }
                    active = true; Method = "pktmon " + t.Substring(0, t.IndexOf(" --file", StringComparison.Ordinal) > 0 ? t.IndexOf(" --file", StringComparison.Ordinal) : t.IndexOf(" -s ", StringComparison.Ordinal));
                    Error = null; clock = Stopwatch.StartNew(); portTimer = new Timer(_ => { try { Ports.Snapshot(Procs); } catch { } }, null, 0, 1000); return true;
                }
                P("stop", 20000); // sobra de uma execução interrompida
            }
            return false;
        }

        void StopRaw() { if (portTimer != null) { portTimer.Dispose(); portTimer = null; } if (active) { active = false; clock.Stop(); Expected = Counted(); StopNote = P("stop", 90000).Out.Trim(); } }
        long Expected; string StopNote;

        /// <summary>Total que o driver contou na placa: gabarito para saber se o arquivo ficou completo.</summary>
        long Counted()
        {
            if (comp == null) return 0; long n = 0;
            try
            {
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                foreach (Dictionary<string, object> g in (IEnumerable)js.DeserializeObject(P("counters --json", 15000).Out)) foreach (Dictionary<string, object> c in (IEnumerable)g["Components"])
                    if (Convert.ToString(c["Id"]) == comp) foreach (Dictionary<string, object> k in (IEnumerable)c["Counters"]) if ((string)k["Name"] == "Upper") foreach (var d in new[] { "Inbound", "Outbound" }) n += Convert.ToInt64(((Dictionary<string, object>)k[d])["Packets"]);
            }
            catch { return 0; }
            return n;
        }

        /// <returns>Caminho do pcap já normalizado, ou null com Error preenchido.</returns>
        public string Finish(CaptureStats st)
        {
            StopRaw(); st.Method = Method; st.Seconds = clock.Elapsed.TotalSeconds;
            string outp = Path.Combine(Util.Session, "netgrid.pcap"); Util.Result r = null;
            foreach (var c in new[] { "etl2pcap \"" + etl + "\" --out \"" + raw + "\"", "pcapng \"" + etl + "\" -o \"" + raw + "\"" }) { r = P(c, 180000); if (File.Exists(raw) && new FileInfo(raw).Length > 0) break; }
            if (!File.Exists(raw)) { Error = "Falha ao converter a captura: " + (r.Out + r.Err).Trim(); return null; }
            var n = PcapNormalizer.Run(raw, outp); st.Converted = n.Converted; st.Duplicates = n.Duplicates; st.Undecoded = n.Undecoded; st.Seen = n.Total; st.Expected = Expected; st.StopNote = StopNote;
            try { File.Delete(etl); File.Delete(raw); } catch { }
            if (n.Written == 0) { Error = "A captura terminou sem nenhum pacote de dados."; return null; }
            return outp;
        }
        public void Dispose() { try { StopRaw(); } catch { } }
    }

    public static class Tshark
    {
        public static string Dir { get { return Path.Combine(Util.BaseDir, "wireshark"); } }
        internal static string Exe { get { return Path.Combine(Dir, "tshark.exe"); } }
        public static bool Available { get { return Environment.Is64BitOperatingSystem && File.Exists(Exe); } }
        static Dictionary<string, string> Env { get { return new Dictionary<string, string> { { "WIRESHARK_CONFIG_DIR", Path.Combine(Util.Session, "ws") } }; } }

        public static readonly string[][] Filters = {
            new[] { "tcp.analysis.retransmission", "Pacotes que precisaram ser reenviados" },
            new[] { "tcp.analysis.window_full", "Um dos lados não deu conta de receber" },
            new[] { "tcp.analysis.duplicate_ack", "Pacotes fora de ordem ou faltando" },
            new[] { "dns.time > 0.5", "Respostas de DNS com mais de meio segundo" } };

        /// <summary>Abre o Wireshark que acompanha o pacote com o filtro já aplicado.</summary>
        public static void OpenGui(string pcap, string filter)
        {
            var p = new ProcessStartInfo(Path.Combine(Dir, "Wireshark.exe"), "-r \"" + pcap + "\"" + (filter == null ? "" : " -Y \"" + filter + "\"")) { UseShellExecute = false };
            foreach (var kv in Env) p.EnvironmentVariables[kv.Key] = kv.Value; Process.Start(p);
        }

        class Agg { public PeerStat P; public Dictionary<string, int> Proc = new Dictionary<string, int>(); }
        static readonly string[] F = { "frame.time_epoch", "ip.src", "ip.dst", "ipv6.src", "ipv6.dst", "tcp.srcport", "tcp.dstport", "tcp.len", "tcp.analysis.retransmission", "tcp.analysis.fast_retransmission", "tcp.analysis.spurious_retransmission",
            "tcp.analysis.duplicate_ack", "tcp.analysis.window_full", "tcp.analysis.zero_window", "tcp.analysis.out_of_order", "tcp.analysis.lost_segment", "tcp.analysis.ack_lost_segment", "dns.time", "dns.qry.name", "dns.a", "dns.aaaa" };

        /// <param name="load">Intervalos (epoch) em que o próprio NetGrid saturou a rede.</param>
        public static void Analyze(string pcap, CaptureStats c, HashSet<string> local, IDictionary<int, string> procs, List<Tuple<double, double>> load, IDictionary<string, string> names, CancellationToken ct)
        {
            var args = "-n -r \"" + pcap + "\" -Y \"tcp || dns.time\" -T fields -E occurrence=a -E aggregator=, " + string.Join(" ", F.Select(x => "-e " + x));
            var peers = new Dictionary<string, Agg>(); double dnsSum = 0; var inv = CultureInfo.InvariantCulture; var host = new Dictionary<string, string>(names); int bad = 0;
            var r = Util.Run(Exe, args, 240000, Encoding.UTF8, line =>
            {
                var v = line.Split('\t'); if (v.Length < F.Length) { bad++; return; }
                double t; if (!double.TryParse(v[0], NumberStyles.Float, inv, out t)) { DateTime dt; if (DateTime.TryParse(v[0], inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt)) t = Util.Epoch(dt); }
                string src = First(v[1] != "" ? v[1] : v[3]), dst = First(v[2] != "" ? v[2] : v[4]);
                if (v[17] != "")
                {
                    double d; double.TryParse(First(v[17]), NumberStyles.Float, inv, out d); c.DnsCount++; dnsSum += d; if (d > c.DnsMax) c.DnsMax = d; string q = First(v[18]);
                    if (d > 0.5) { c.DnsSlow++; if (c.SlowDnsList.Count < 30) c.SlowDnsList.Add(new SlowDns { Name = q, Server = src, Seconds = d }); }
                    if (q != "") foreach (var ip in (v[19] + "," + v[20]).Split(',')) if (ip != "") host[ip] = q;
                }
                if (v[5] == "") return;
                c.Tcp++; bool outbound = local.Contains(src); string peer = outbound ? dst : src; int lport; int.TryParse(First(outbound ? v[5] : v[6]), out lport);
                long len; long.TryParse(First(v[7]), out len);
                long segs = len <= 0 ? 0 : (len + 1399) / 1400; // a placa agrupa segmentos; conta os que foram ao fio
                Agg a; if (!peers.TryGetValue(peer, out a)) peers[peer] = a = new Agg { P = new PeerStat { Ip = peer } };
                a.P.Segments += segs; a.P.MBytes += len / 1048576.0; string pn; if (len > 0 && procs.TryGetValue(lport, out pn)) { int k; a.Proc.TryGetValue(pn, out k); a.Proc[pn] = k + 1; }
                bool busy = load.Any(x => t >= x.Item1 && t <= x.Item2 + 1);
                if (outbound) c.OutSegs += segs; else c.InSegs += segs; if (busy) c.SegsLoad += segs; else c.SegsIdle += segs;
                if (v[8] != "") { long n = Math.Max(1, segs); if (outbound) c.RetransOut += n; else c.RetransIn += n; if (busy) c.RetransLoad += n; else c.RetransIdle += n; a.P.Retrans += n; if (v[9] != "") c.Fast++; if (v[10] != "") c.Spurious++; }
                if (v[11] != "") { if (outbound) c.DupAckOut++; else c.DupAckIn++; a.P.DupAcks++; }
                if (v[12] != "") { if (outbound) c.WindowFullByUs++; else c.WindowFullByRemote++; }
                if (v[13] != "") { if (outbound) c.ZeroWindowOurs++; else c.ZeroWindowRemote++; }
                if (v[14] != "") { c.OutOfOrder++; a.P.OutOfOrder++; } if (v[15] != "") c.LostSeg++; if (v[16] != "") c.AckLost++;
            }, ct, Env, false);
            c.TimedOut = r.Code != 0;
            if (r.Code != 0 && c.Tcp == 0) throw new Exception("tshark: " + (r.Err.Length > 300 ? r.Err.Substring(0, 300) : r.Err).Trim());
            c.DnsAvg = c.DnsCount > 0 ? dnsSum / c.DnsCount : 0;
            foreach (var a in peers.Values) { string h; a.P.Host = host.TryGetValue(a.P.Ip, out h) ? h : a.P.Ip; a.P.Process = a.Proc.Count == 0 ? "" : a.Proc.OrderByDescending(x => x.Value).First().Key; }
            c.Peers = peers.Values.Select(a => a.P).OrderByDescending(p => p.Retrans).ThenByDescending(p => p.MBytes).Take(15).ToList();
            c.Packets = c.Tcp + c.DnsCount; c.Ran = true;
        }
        static string First(string s) { int i = s.IndexOf(','); return i < 0 ? s : s.Substring(0, i); }

        public static HashSet<string> LocalIps() { return new HashSet<string>(NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => { var s = u.Address.ToString(); int p = s.IndexOf('%'); return p < 0 ? s : s.Substring(0, p); })); }

        /// <summary>IP → nome, a partir do cache DNS do Windows (cobre conexões abertas antes da captura).</summary>
        public static Dictionary<string, string> DnsCache() { var d = new Dictionary<string, string>(); foreach (var o in Util.Wmi("SELECT Entry,Data,Type FROM MSFT_DNSClientCache", @"root\StandardCimv2")) { var ty = o.S("Type"); if ((ty == "1" || ty == "28") && o.S("Data") != "") d[o.S("Data")] = o.S("Entry"); } return d; }
    }
}
