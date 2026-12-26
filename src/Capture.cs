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
    /// <summary>O que gravar. Filters nulo = tudo o que passa pela placa em uso; com filtros, vale para todas as placas.</summary>
    public class Plan
    {
        public string[] Filters; public int Snap = 256, Mb = 768;
        /// <summary>Intervalo, em ms, para anotar qual programa usa cada porta. Cada consulta custa menos de 2 ms; conexões mais curtas que o intervalo ficam sem dono.</summary>
        public int Poll = 20;
        /// <summary>Só o que conta a história de uma queda: abertura e recusa de conexões, DNS, DHCP, ARP e ICMP. O conteúdo das conexões não é gravado. DHCP inteiro cabe em 600 bytes.</summary>
        public static readonly Plan Watch = new Plan { Snap = 600, Mb = 256, Poll = 1000, Filters = new[] { "NetGridSyn -t TCP SYN", "NetGridRst -t TCP RST", "NetGridDns -p 53", "NetGridDhcp -t UDP -p 67", "NetGridArp -d ARP", "NetGridIcmp -t ICMP", "NetGridIcmp6 -t ICMPv6" } };
    }

    /// <summary>Captura com o pktmon do próprio Windows: nenhum driver é instalado na máquina do cliente.</summary>
    public class Capture : IDisposable
    {
        // Com 512 bytes por pacote o log circular dava a volta em conexões rápidas e apagava o começo da captura.
        static Capture live; // a captura em andamento, para nunca ficar ligada depois que o programa fecha
        readonly string etl = Path.Combine(Util.Session, "captura.etl"), raw = Path.Combine(Util.Session, "bruta.pcapng");
        bool active, light; string comp; Timer portTimer; Stopwatch clock;
        readonly Dictionary<int, List<Tuple<double, int, string>>> owners = new Dictionary<int, List<Tuple<double, int, string>>>();
        /// <summary>Programa que usava a porta local naquele instante. Numa vigia longa a mesma porta passa por vários programas.</summary>
        public string Who(int port, double t) { string s; return track ? Owner(port, t) : Procs.TryGetValue(port, out s) ? s : null; }
        public string WhoUdp(int port, double t) { return Owner(port | Udp, t); }
        const int Udp = 1 << 16; bool track;
        string Owner(int port, double t)
        {
            List<Tuple<double, int, string>> l; lock (owners) { if (!owners.TryGetValue(port, out l)) return null; var x = l.LastOrDefault(o => o.Item1 <= t + 1.5); return x == null || t - x.Item1 > 86400 ? null : x.Item3; }
        }
        readonly Dictionary<int, Tuple<double, string>> names = new Dictionary<int, Tuple<double, string>>();
        /// <summary>Nome do programa, lembrado por alguns segundos: procurar um processo já fechado é a parte cara. Fechado fica sem nome, porque um número não diz nada a ninguém.</summary>
        string Name(int pid, double now) { Tuple<double, string> c; if (names.TryGetValue(pid, out c) && now < c.Item1) return c.Item2; string n = Ports.Pname(pid); if (n.StartsWith("PID ")) n = null; names[pid] = Tuple.Create(now + 5, n); return n; }
        void Track()
        {
            double now = Util.Now; var seen = new Dictionary<int, List<int>>(); foreach (var r in Ports.Owners().Concat(Ports.UdpOwners().Select(u => Tuple.Create(u.Item1 | Udp, u.Item2)))) { List<int> p; if (!seen.TryGetValue(r.Item1, out p)) seen[r.Item1] = p = new List<int>(1); p.Add(r.Item2); }
            // Vários programas podem dividir uma porta (5353, por exemplo): enquanto o dono anotado estiver nela, nada muda.
            lock (owners) foreach (var kv in seen) { List<Tuple<double, int, string>> l; if (owners.TryGetValue(kv.Key, out l) && kv.Value.Contains(l[l.Count - 1].Item2)) continue; foreach (int pid in kv.Value) { string n = Name(pid, now); if (n == null) continue; if (l == null) owners[kv.Key] = l = new List<Tuple<double, int, string>>(1); l.Add(Tuple.Create(now, pid, n)); break; } }
        }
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

        static void ClearFilters() { if (P("filter list", 15000).Out.Contains("NetGrid")) P("filter remove", 15000); }

        /// <param name="plan">Nulo no diagnóstico, que tem os próprios limites e só anota o programa de cada porta.</param>
        public bool Start(int ifIndex, Plan plan = null)
        {
            ClearFilters(); // sobra de uma vigia interrompida deixaria o diagnóstico cego
            track = plan != null; if (plan == null) plan = new Plan(); light = plan.Filters != null; string id = comp = light ? null : Component(ifIndex), f = " \"" + etl + "\""; int MaxMb = plan.Mb, SnapLen = plan.Snap;
            if (light) foreach (var x in plan.Filters) { var r = P("filter add " + x, 15000); if (r.Code != 0) { Error = "filtro " + x + ": " + (r.Out + r.Err).Trim(); ClearFilters(); return false; } }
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
                    active = true; live = this; Method = "pktmon " + t.Substring(0, t.IndexOf(" --file", StringComparison.Ordinal) > 0 ? t.IndexOf(" --file", StringComparison.Ordinal) : t.IndexOf(" -s ", StringComparison.Ordinal));
                    Error = null; clock = Stopwatch.StartNew(); int inside = 0; portTimer = new Timer(_ => { if (Interlocked.Exchange(ref inside, 1) == 1) return; try { if (track) Track(); else Ports.Snapshot(Procs); } catch { } finally { inside = 0; } }, null, 0, track ? plan.Poll : 1000); return true;
                }
                P("stop", 20000); // sobra de uma execução interrompida
            }
            if (light) ClearFilters(); return false;
        }

        void StopRaw() { if (portTimer != null) { portTimer.Dispose(); portTimer = null; } if (active) { active = false; live = null; clock.Stop(); Expected = Counted(); StopNote = P("stop", 90000).Out.Trim(); if (light) ClearFilters(); } }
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
        public string Finish(CaptureStats st, string name = "netgrid.pcap")
        {
            StopRaw(); st.Method = Method; st.Seconds = clock.Elapsed.TotalSeconds;
            string outp = Path.Combine(Util.Session, name); Util.Result r = null;
            foreach (var c in new[] { "etl2pcap \"" + etl + "\" --out \"" + raw + "\"", "pcapng \"" + etl + "\" -o \"" + raw + "\"" }) { r = P(c, 180000); if (File.Exists(raw) && new FileInfo(raw).Length > 0) break; }
            if (!File.Exists(raw)) { Error = "Falha ao converter a captura: " + (r.Out + r.Err).Trim(); return null; }
            var n = PcapNormalizer.Run(raw, outp); st.Converted = n.Converted; st.Duplicates = n.Duplicates; st.Undecoded = n.Undecoded; st.Seen = n.Total; st.Expected = Expected; st.StopNote = StopNote;
            try { File.Delete(etl); File.Delete(raw); } catch { }
            if (n.Written == 0) { Error = "A captura terminou sem nenhum pacote de dados."; return null; }
            return outp;
        }
        public void Dispose() { try { StopRaw(); } catch { } }
        /// <summary>Encerra o que ainda estiver gravando e devolve os filtros do Windows ao que eram.</summary>
        public static void Abort() { var c = live; if (c != null) c.Dispose(); }
    }

    public static class Tshark
    {
        public static string Dir { get { return Path.Combine(Util.BaseDir, "wireshark"); } }
        internal static string Exe { get { return Path.Combine(Dir, "tshark.exe"); } }
        public static bool Available { get { return Environment.Is64BitOperatingSystem && File.Exists(Exe); } }
        internal static Dictionary<string, string> Env { get { return new Dictionary<string, string> { { "WIRESHARK_CONFIG_DIR", Path.Combine(Util.Session, "ws") } }; } }

        public static readonly string[][] Filters = {
            new[] { "tcp.analysis.retransmission", "Pacotes que precisaram ser reenviados" },
            new[] { "tcp.analysis.window_full", "Um dos lados não deu conta de receber" },
            new[] { "tcp.analysis.duplicate_ack", "Pacotes fora de ordem ou faltando" },
            new[] { "dns.time > 0.5", "Respostas de DNS com mais de meio segundo" },
            new[] { "dns.flags.rcode > 0", "Consultas de DNS que terminaram em erro" },
            new[] { "tcp.flags.syn == 1 && tcp.analysis.retransmission", "Conexões que precisaram insistir para abrir" },
            new[] { "tcp.flags.reset == 1", "Conexões recusadas ou encerradas à força" } };

        /// <summary>Abre o Wireshark que acompanha o pacote com o filtro já aplicado.</summary>
        public static void OpenGui(string pcap, string filter)
        {
            string cfg = Env["WIRESHARK_CONFIG_DIR"]; WiresharkPt.Prepare(cfg);
            // Os decodificadores do Wireshark não devem rodar como administrador: usa o token da área de trabalho quando dá.
            if (Util.IsAdmin) try { string o; if (Unelevated.Run("set \"WIRESHARK_CONFIG_DIR=" + cfg + "\" & start \"\" \"" + Path.Combine(Dir, "Wireshark.exe") + "\" -r \"" + pcap + "\"" + (filter == null ? "" : " -Y \"" + filter + "\""), CancellationToken.None, out o) == 0) return; } catch { }
            var p = new ProcessStartInfo(Path.Combine(Dir, "Wireshark.exe"), "-r \"" + pcap + "\"" + (filter == null ? "" : " -Y \"" + filter + "\"")) { UseShellExecute = false };
            foreach (var kv in Env) p.EnvironmentVariables[kv.Key] = kv.Value; Process.Start(p);
        }

        /// <summary>Um arquivo malicioso ataca pelos decodificadores raros; o relatório só precisa destes.</summary>
        internal static readonly string Safe = "--disable-all-protocols " + string.Concat("frame eth ethertype llc sll raw null loop ppp pppoes vlan wlan radiotap wlan_radio ip ipv6 ipv6.fraghdr tcp udp dns arp dhcp icmp icmpv6 data".Split(' ').Select(p => "--enable-protocol " + p + " "));

        class Agg { public PeerStat P; public Dictionary<string, int> Proc = new Dictionary<string, int>(); }
        /// <summary>Uma tentativa de conexão feita por este computador.</summary>
        class Conn { public string Ip, Who; public int Port, Syns; public double First, Rtt = -1, Asked, Reply = -1; public bool Open, Refused, Done, Busy; }
        /// <summary>O que o analisador precisa saber sobre a máquina e o teste para interpretar os pacotes.</summary>
        public class Context
        {
            public HashSet<string> Local = new HashSet<string>(), Macs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Func<int, double, string> Who = (p, t) => null;
            public List<Tuple<double, double>> Load = new List<Tuple<double, double>>(); // intervalos (epoch) em que o próprio NetGrid saturou a rede
            public IDictionary<string, string> Names = new Dictionary<string, string>();
            public HashSet<string> Probes = new HashSet<string>(); // destinos que o próprio NetGrid testa: falhas neles já são tratadas em outro lugar
            public int Top = 1; /* multiplica o tamanho das listas */ public bool Foreign; /* arquivo de terceiros: só liga os decodificadores necessários */ public Func<string, string> Named = ip => ip; public List<string> Dns; public string Gateway; public List<NetMark> Marks; // Dns nulo = considera todos os servidores
        }
        public class NetMark { public double T; public string Kind, Text; } // "arp?" pergunta pelo roteador, "arp!" resposta dele, "dhcp"

        static readonly string[] F = { "frame.time_epoch", "ip.src", "ip.dst", "ipv6.src", "ipv6.dst", "tcp.srcport", "tcp.dstport", "tcp.len", "tcp.analysis.retransmission", "tcp.analysis.fast_retransmission", "tcp.analysis.spurious_retransmission",
            "tcp.analysis.duplicate_ack", "tcp.analysis.window_full", "tcp.analysis.zero_window", "tcp.analysis.out_of_order", "tcp.analysis.lost_segment", "tcp.analysis.ack_lost_segment", "dns.time", "dns.qry.name", "dns.a", "dns.aaaa",
            /* 21 */ "tcp.flags.syn", "tcp.flags.ack", "tcp.flags.reset", "dns.flags.response", "dns.flags.rcode", "dns.id", /* 27 */ "arp.opcode", "arp.src.hw_mac", "arp.src.proto_ipv4", "arp.dst.proto_ipv4", /* 31 */ "dhcp.option.dhcp", "dhcp.option.dhcp_server_id",
            /* 33 */ "icmp.type", "icmp.code", "icmp.mtu", "icmpv6.type", "icmpv6.mtu", "ip.proto", "ipv6.nxt", /* 40 */ "udp.srcport", "udp.dstport", "dhcp.hw.mac_addr", "dhcp.type" };
        static readonly string Me = Process.GetCurrentProcess().ProcessName;
        static bool On(string s) { s = First(s); return s == "1" || s == "True"; }
        static double Mid(List<double> l) { if (l.Count == 0) return -1; l.Sort(); return l[l.Count / 2]; }
        internal static bool Lan(string ip) { System.Net.IPAddress a; return System.Net.IPAddress.TryParse(ip, out a) && Guard.Local(a); }

        public static void Analyze(string pcap, CaptureStats c, Context x, CancellationToken ct)
        {
            var args = (x.Foreign ? Safe : "") + "-n -r \"" + pcap + "\" -Y \"tcp || dns || arp || dhcp || icmp || icmpv6\" -T fields -E occurrence=a -E aggregator=, " + string.Join(" ", F.Select(f => "-e " + f));
            var peers = new Dictionary<string, Agg>(); double dnsSum = 0, last = 0; var inv = CultureInfo.InvariantCulture; var host = new Dictionary<string, string>(x.Names); int bad = 0; var load = x.Load; var local = x.Local;
            var open = new Dictionary<string, Conn>(); var conns = new List<Conn>(); var asked = new Dictionary<string, Tuple<double, string, string>>(); var claims = new Dictionary<string, List<string>>(); var errs = new Dictionary<string, DnsError>();
            Action<string, string, string> dnsErr = (name, server, kind) => { string k = kind + "|" + name + "|" + server; DnsError e; if (!errs.TryGetValue(k, out e)) errs[k] = e = new DnsError { Name = name, Server = server, Kind = kind }; e.Count++; };
            Action<double, string, string> mark = (t, k, s) => { if (x.Marks != null && x.Marks.Count < 200000) x.Marks.Add(new NetMark { T = t, Kind = k, Text = s }); };
            var r = Util.Run(Exe, args, 240000, Encoding.UTF8, line =>
            {
                var v = line.Split('\t'); if (v.Length < F.Length) { bad++; return; }
                double t; if (!double.TryParse(v[0], NumberStyles.Float, inv, out t)) { DateTime dt; if (DateTime.TryParse(v[0], inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt)) t = Util.Epoch(dt); }
                string src = First(v[1] != "" ? v[1] : v[3]), dst = First(v[2] != "" ? v[2] : v[4]); if (t > last) last = t;
                if (v[27] != "") { Arp(v, t, x, claims, mark); return; }
                // Um aviso ICMP traz dentro dele o cabeçalho do pacote recusado: sem sair aqui, ele contaria como TCP ou DNS.
                if (v[33] != "" || v[36] != "")
                {
                    bool big = First(v[33]) == "3" && First(v[34]) == "4" || First(v[36]) == "2"; string inner = (v[33] != "" ? v[38] : v[39]).Split(',').Last();
                    if (big && (inner == "6" || inner == "17") && !local.Contains(src)) { c.TooBig++; int m; int.TryParse(First(v[33] != "" ? v[35] : v[37]), out m); if (m > 0) c.TooBigMtu = m; } return; // o teste de MTU do NetGrid usa ping e fica de fora
                }
                if (v[31] != "" || v[43] != "")
                {
                    string ty = First(v[31]), sv = First(v[32]); if (ty == "" && First(v[43]) == "2") { ty = "2"; sv = src; } /* no diagnóstico o pacote é cortado antes das opções: vale quem enviou a resposta */ if ((ty == "2" || ty == "5") && sv != "" && !local.Contains(sv) && !c.DhcpServers.Contains(sv)) c.DhcpServers.Add(sv);
                    if (x.Macs.Contains(First(v[42]).Replace(':', '-'))) mark(t, "dhcp", ty == "1" ? "procurou um servidor de endereços" : ty == "3" ? "pediu um endereço IP" : ty == "5" ? "recebeu o endereço de " + sv : ty == "6" ? "teve o endereço recusado por " + sv : ""); return;
                }
                if (v[24] != "" && v[40] != "")
                {
                    string q = First(v[18]), port = First(On(v[24]) ? v[41] : v[40]), server = On(v[24]) ? src : dst, key = First(v[26]) + "|" + port + "|" + server + "|" + q; bool mine = x.Dns == null || x.Dns.Count == 0 || x.Dns.Contains(server);
                    if (!On(v[24])) { if (local.Contains(src) && mine && !asked.ContainsKey(key)) asked[key] = Tuple.Create(t, q, server); }
                    else
                    {
                        asked.Remove(key); string rc = First(v[25]);
                        if (mine && local.Contains(dst) && rc != "" && rc != "0") { if (rc == "2") { c.DnsServFail++; dnsErr(q, server, "o servidor falhou"); } else if (rc == "3") { c.DnsNx++; dnsErr(q, server, "o nome não existe"); } else { c.DnsRefused++; dnsErr(q, server, rc == "5" ? "o servidor recusou" : "erro " + rc); } }
                    }
                }
                if (v[17] != "")
                {
                    double d; double.TryParse(First(v[17]), NumberStyles.Float, inv, out d); c.DnsCount++; dnsSum += d; if (d > c.DnsMax) c.DnsMax = d; string q = First(v[18]);
                    if (d > 0.5) { c.DnsSlow++; if (c.SlowDnsList.Count < 30) c.SlowDnsList.Add(new SlowDns { Name = q, Server = src, Seconds = d }); }
                    if (q != "") foreach (var ip in (v[19] + "," + v[20]).Split(',')) if (ip != "") host[ip] = q;
                }
                if (v[5] == "") return;
                c.Tcp++; bool outbound = local.Contains(src); string peer = outbound ? dst : src; int lport, rport; int.TryParse(First(outbound ? v[5] : v[6]), out lport); int.TryParse(First(outbound ? v[6] : v[5]), out rport);
                long len; long.TryParse(First(v[7]), out len);
                long segs = len <= 0 ? 0 : (len + 1399) / 1400; // a placa agrupa segmentos; conta os que foram ao fio
                Agg a; if (!peers.TryGetValue(peer, out a)) peers[peer] = a = new Agg { P = new PeerStat { Ip = peer } };
                a.P.Segments += segs; a.P.MBytes += len / 1048576.0; string pn; if (len > 0 && (pn = x.Who(lport, t)) != null) { int k; a.Proc.TryGetValue(pn, out k); a.Proc[pn] = k + 1; }
                bool busy = load.Any(z => t >= z.Item1 && t <= z.Item2 + 1);
                if (outbound || local.Contains(dst)) Connection(v, t, lport + "|" + peer + "|" + rport, peer, lport, rport, outbound, len, busy, x, open, conns);
                if (outbound) c.OutSegs += segs; else c.InSegs += segs; if (busy) c.SegsLoad += segs; else c.SegsIdle += segs;
                // Insistir para abrir conexão com um destino mudo não é perda de dados: isso é contado em Failed.
                if (v[8] != "" && !(len == 0 && On(v[21]))) { long n = Math.Max(1, segs); if (outbound) c.RetransOut += n; else c.RetransIn += n; if (busy) c.RetransLoad += n; else c.RetransIdle += n; a.P.Retrans += n; if (v[9] != "") c.Fast++; if (v[10] != "") c.Spurious++; }
                if (v[11] != "") { if (outbound) c.DupAckOut++; else c.DupAckIn++; a.P.DupAcks++; }
                if (v[12] != "") { if (outbound) c.WindowFullByUs++; else c.WindowFullByRemote++; }
                if (v[13] != "") { if (outbound) c.ZeroWindowOurs++; else c.ZeroWindowRemote++; }
                if (v[14] != "") { c.OutOfOrder++; a.P.OutOfOrder++; } if (v[15] != "") c.LostSeg++; if (v[16] != "") c.AckLost++;
            }, ct, Env, false);
            c.TimedOut = r.Code != 0;
            if (r.Code != 0 && c.Tcp == 0) throw new Exception("tshark: " + (r.Err.Length > 300 ? r.Err.Substring(0, 300) : r.Err).Trim());
            c.DnsAvg = c.DnsCount > 0 ? dnsSum / c.DnsCount : 0; Func<string, string> named = x.Named = ip => { string h; return host.TryGetValue(ip, out h) ? h : ip; };
            foreach (var a in peers.Values) { a.P.Host = named(a.P.Ip); a.P.Process = a.Proc.Count == 0 ? "" : a.Proc.OrderByDescending(z => z.Value).First().Key; }
            c.Peers = peers.Values.Select(a => a.P).OrderByDescending(p => p.Retrans).ThenByDescending(p => p.MBytes).Take(15 * x.Top).ToList();

            foreach (var q in asked.Values.Where(q => last - q.Item1 > 3)) { c.DnsNoAnswer++; dnsErr(q.Item2, q.Item3, "sem resposta"); }
            c.DnsErrors = errs.Values.OrderBy(e => e.Kind == "o nome não existe").ThenByDescending(e => e.Count).Take(30).ToList(); Outcome(c, conns, x, last, named);
            // Um repetidor de Wi-Fi pode mostrar o mesmo aparelho com dois MACs; só o vaivém, ou alguém usando o nosso IP, é conflito.
            foreach (var kv in claims) { var others = kv.Value.Distinct().ToList(); bool own = local.Contains(kv.Key); if (own ? others.Any(m => !x.Macs.Contains(m)) && (x.Macs.Count > 0 || others.Count > 1) : others.Count > 1 && kv.Value.Count > 2) c.Conflicts.Add(new IpConflict { Ip = kv.Key, Macs = others, Own = own, Router = kv.Key == x.Gateway }); }
            c.Packets = c.Tcp + c.DnsCount; c.Ran = true;
        }

        static void Arp(string[] v, double t, Context x, Dictionary<string, List<string>> claims, Action<double, string, string> mark)
        {
            string ip = First(v[29]), mac = First(v[28]).ToUpperInvariant().Replace(':', '-'); if (ip == "" || ip == "0.0.0.0") return; // 0.0.0.0: alguém só conferindo se o endereço está livre
            if (x.Local.Contains(ip) || !x.Macs.Contains(mac)) { List<string> l; if (!claims.TryGetValue(ip, out l)) claims[ip] = l = new List<string>(); if (l.Count == 0 || l[l.Count - 1] != mac) l.Add(mac); }
            if (x.Gateway == null) return; if (First(v[30]) == x.Gateway && x.Local.Contains(ip) && First(v[27]) == "1") mark(t, "arp?", ""); else if (ip == x.Gateway) mark(t, "arp!", mac);
        }

        static void Connection(string[] v, double t, string key, string peer, int lport, int rport, bool outbound, long len, bool busy, Context x, Dictionary<string, Conn> open, List<Conn> all)
        {
            Conn n; open.TryGetValue(key, out n); bool syn = On(v[21]), ack = On(v[22]);
            if (outbound && syn && !ack)
            {
                if (n == null || n.Open || t - n.First > 30) { open[key] = n = new Conn { Ip = peer, Port = rport, First = t, Busy = busy }; all.Add(n); } n.Syns++; if (n.Who == null) n.Who = x.Who(lport, t); return;
            }
            if (n == null) return; if (n.Who == null) n.Who = x.Who(lport, t);
            if (!outbound && syn && ack) { if (!n.Open) { n.Open = true; n.Refused = false; if (n.Syns == 1) n.Rtt = t - n.First; } return; }
            if (!outbound && On(v[23]) && !n.Open) { n.Refused = true; return; }
            // Só a primeira pergunta e resposta: depois disso o silêncio pode ser do usuário, não do servidor.
            if (len <= 0 || n.Done || !n.Open) return; if (v[8] != "") { n.Done = true; return; }
            if (outbound) n.Asked = t; else { n.Done = true; if (n.Asked > 0 && n.Rtt >= 0) n.Reply = Math.Max(0, t - n.Asked - n.Rtt); }
        }

        static void Outcome(CaptureStats c, List<Conn> conns, Context x, double last, Func<string, string> named)
        {
            Func<Conn, bool> foreign = n => n.Who != Me && !(n.Who == null && x.Probes.Contains(n.Ip)); var fail = new Dictionary<string, FailedConn>(); var good = new Dictionary<string, List<Conn>>();
            foreach (var n in conns)
            {
                // Um só pedido sem resposta é o navegador que desistiu ao conectar por outro caminho; dois ou mais são falha.
                bool dead = !n.Open && !n.Refused && n.Syns >= 2 && last - n.First >= 2.5, v6 = n.Ip.Contains(":") && !Lan(n.Ip); if (!n.Open && !n.Refused && !dead) continue;
                if (v6) { c.V6Connects++; if (n.Open) c.V6Ok++; else if (dead) c.V6Dead++; } if (!foreign(n)) continue; c.Connects++; string who = n.Who ?? "", k;
                if (n.Open) { if (n.Rtt < 0 || n.Busy) continue; k = named(n.Ip) + "|" + n.Port; List<Conn> l; if (!good.TryGetValue(k, out l)) good[k] = l = new List<Conn>(); l.Add(n); continue; }
                k = who + "|" + named(n.Ip) + "|" + n.Port + "|" + n.Refused; FailedConn f; if (!fail.TryGetValue(k, out f)) fail[k] = f = new FailedConn { Process = who, Host = named(n.Ip), Ip = n.Ip, Port = n.Port, Refused = n.Refused, Lan = Lan(n.Ip) }; f.Count++;
            }
            c.Failed = fail.Values.OrderByDescending(f => f.Count).Take(30).ToList();
            c.Servers = good.Values.Select(l => new ServerTime { Host = named(l[0].Ip), Ip = l[0].Ip, Port = l[0].Port, Conns = l.Count, Process = string.Join(", ", l.Where(n => n.Who != null).GroupBy(n => n.Who).OrderByDescending(g => g.Count()).Take(2).Select(g => g.Key)), ConnectMs = 1000 * Mid(l.Select(n => n.Rtt).ToList()), ReplyMs = l.Any(n => n.Reply >= 0) ? 1000 * Mid(l.Where(n => n.Reply >= 0).Select(n => n.Reply).ToList()) : -1 }).OrderByDescending(s => s.ConnectMs + Math.Max(0, s.ReplyMs)).Take(20 * x.Top).ToList();
        }
        internal static string First(string s) { int i = s.IndexOf(','); return i < 0 ? s : s.Substring(0, i); }

        public static HashSet<string> LocalIps() { return new HashSet<string>(NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => { var s = u.Address.ToString(); int p = s.IndexOf('%'); return p < 0 ? s : s.Substring(0, p); })); }

        /// <summary>Copia só os trechos de tempo pedidos. Devolve null se nada sobrar.</summary>
        public static string Slice(string pcap, string dst, List<Tuple<double, double>> windows)
        {
            var inv = CultureInfo.InvariantCulture; string f = string.Join(" || ", windows.Select(w => "(frame.time_epoch >= " + w.Item1.ToString("0.000", inv) + " && frame.time_epoch <= " + w.Item2.ToString("0.000", inv) + ")"));
            // centenas de falhas não cabem na linha de comando do Windows: guarda da primeira à última
            if (f.Length > 30000) f = "frame.time_epoch >= " + windows[0].Item1.ToString("0.000", inv) + " && frame.time_epoch <= " + windows[windows.Count - 1].Item2.ToString("0.000", inv);
            var r = Util.Run(Exe, "-n -r \"" + pcap + "\" -Y \"" + f + "\" -F pcap -w \"" + dst + "\"", 180000, Encoding.UTF8, null, CancellationToken.None, Env); if (r.Code != 0) throw new Exception("tshark: " + r.Err.Trim()); return File.Exists(dst) && new FileInfo(dst).Length > 24 ? dst : null;
        }

        public static HashSet<string> LocalMacs() { return new HashSet<string>(NetworkInterface.GetAllNetworkInterfaces().Select(n => string.Join("-", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")))).Where(m => m != ""), StringComparer.OrdinalIgnoreCase); }

        /// <summary>IP → nome, a partir do cache DNS do Windows (cobre conexões abertas antes da captura).</summary>
        public static Dictionary<string, string> DnsCache() { var d = new Dictionary<string, string>(); foreach (var o in Util.Wmi("SELECT Entry,Data,Type FROM MSFT_DNSClientCache", @"root\StandardCimv2")) { var ty = o.S("Type"); if ((ty == "1" || ty == "28") && o.S("Data") != "") d[o.S("Data")] = o.S("Entry"); } return d; }
    }
}
