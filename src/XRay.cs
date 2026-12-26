using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>Raio X de um programa: com quais servidores ele fala, de quem são e onde está a demora.</summary>
    public static class XRay
    {
        public class Server { public string Host, Ip, Proc; public bool Udp; public int Port, Conns; public long Down, Up, Segs, Retrans; public double Ms = -1, Reply = -1; public bool Pinged; public Owner Own = new Owner(); public double RetransPct { get { return Segs == 0 ? 0 : 100.0 * Retrans / Segs; } } }
        public class Shot { public double Start, Seconds; public List<Server> Servers = new List<Server>(); public CaptureStats Capture = new CaptureStats(); public string Pcap; public double Ping = -1; }

        public const int MaxSeconds = 180; public static string Target; public static Shot Last; public static bool Refilter; public static double Elapsed = -1;
        static readonly string Me = Process.GetCurrentProcess().ProcessName;

        /// <summary>Programas com janela aberta ou falando com a internet agora.</summary>
        public static List<string> Running()
        {
            var win = new List<string>(); foreach (var p in Process.GetProcesses()) try { if (p.MainWindowHandle != IntPtr.Zero && p.SessionId > 0) win.Add(p.ProcessName); } catch { } finally { p.Dispose(); } var talk = Guard.Talk().Select(b => b.Name).ToList(); var hide = new[] { Me, "TextInputHost", "ApplicationFrameHost", "SystemSettings", "explorer", "Windows", "svchost", "ShellExperienceHost", "Wireshark" };
            return win.Where(talk.Contains).Concat(win).Concat(talk).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !hide.Contains(n, StringComparer.OrdinalIgnoreCase)).Take(14).ToList();
        }

        public static List<Item> Run(Action<string> log, CancellationToken ct)
        {
            if (Refilter) { Refilter = false; if (Last != null) { Complete(Last, Target); return Items(Last, Target); } } Clear(); var s = new Shot { Start = Util.Now }; var link = NetInfo.Collect(); Capture cap = null; string p;
            log(Target == null ? "Gravando todos os programas. Use o que você quer examinar." : "Gravando. Use o " + Target + " agora, do jeito que ele fica lento."); try { p = Traffic.Record(new Plan { Snap = 256 }, link, MaxSeconds, s.Capture, ct, x => Elapsed = x, out cap); } finally { Elapsed = -1; }
            s.Pcap = p; s.Seconds = s.Capture.Seconds; log("Analisando com o Wireshark"); var local = Tshark.LocalIps(); Build(s, p, new Tshark.Context { Local = local, Macs = Tshark.LocalMacs(), Who = cap.Who, Names = Tshark.DnsCache(), Dns = link.Dns, Gateway = link.Gateway, Top = 100 }, cap.WhoUdp);
            log("Identificando de quem são os servidores e medindo a distância"); Complete(s, Target); Last = s; return Items(s, Target);
        }

        /// <summary>Junta a contagem de dados de cada conversa com o que o Wireshark mediu nela.</summary>
        public static void Build(Shot s, string pcap, Tshark.Context x, Func<int, double, string> udp)
        {
            Tshark.Analyze(pcap, s.Capture, x, CancellationToken.None); var peers = s.Capture.Peers.ToDictionary(p => p.Ip); var times = s.Capture.Servers.GroupBy(v => v.Host + "|" + v.Port).ToDictionary(g => g.Key, g => g.First());
            foreach (var g in Traffic.Flows(pcap, x.Local, x.Who, udp).Where(f => f.Port != 53 && !Tshark.Lan(f.Ip) && f.Proc != Me && !(f.Udp && f.PkDown == 0)).GroupBy(f => Tuple.Create(f.Proc, f.Ip, f.Port, f.Udp)))
            {
                var v = new Server { Proc = g.Key.Item1, Ip = g.Key.Item2, Port = g.Key.Item3, Udp = g.Key.Item4, Host = x.Named(g.Key.Item2), Conns = g.Count(), Down = g.Sum(f => f.Down), Up = g.Sum(f => f.Up) }; ServerTime t; PeerStat ps;
                if (!v.Udp && times.TryGetValue(v.Host + "|" + v.Port, out t)) { v.Ms = t.ConnectMs; v.Reply = t.ReplyMs; } if (!v.Udp && peers.TryGetValue(v.Ip, out ps)) { v.Segs = ps.Segments; v.Retrans = ps.Retrans; } s.Servers.Add(v);
            }
            // O nome do host pode ter vários IPs: na tela ele aparece uma vez, com o pior tempo.
            s.Servers = s.Servers.OrderByDescending(v => v.Down + v.Up).ToList();
        }

        static List<Server> Of(Shot s, string who) { return s.Servers.Where(v => who == null || v.Proc.Equals(who, StringComparison.OrdinalIgnoreCase)).ToList(); }
        /// <summary>Nome da empresa e, para conversas que já estavam abertas antes da gravação, uma medição de tempo até o servidor.</summary>
        public static void Complete(Shot s, string who)
        {
            var l = Of(s, who).Take(30).ToList(); var own = Owner.Many(l.Select(v => v.Ip)); foreach (var v in l) v.Own = own[v.Ip];
            var names = l.Where(v => v.Host == v.Ip).GroupBy(v => v.Ip).Take(20).Select(g => Task.Run(() => { try { var r = Dns.GetHostEntryAsync(IPAddress.Parse(g.Key)); if (r.Wait(2500) && r.Result.HostName != g.Key) foreach (var v in g) v.Host = r.Result.HostName; } catch { } })).ToArray();
            var ping = l.Where(v => v.Ms < 0).Take(14).Select(v => Task.Factory.StartNew(() => { string er; double best = -1; if (!v.Udp) for (int i = 0; i < 3; i++) { double ms = NetTests.TcpMs(IPAddress.Parse(v.Ip), v.Port, 1500, out er); if (ms >= 0 && (best < 0 || ms < best)) best = ms; } else { var r = NetTests.PingMany(v.Ip, "", 5, 100, CancellationToken.None); if (r.Answered) best = r.Avg; } if (best >= 0) { v.Ms = best; v.Pinged = true; } }, TaskCreationOptions.LongRunning)).ToArray();
            if (s.Ping < 0) { var r = NetTests.PingMany("1.1.1.1", "", 5, 100, CancellationToken.None); if (r.Answered) s.Ping = r.Avg; } Task.WaitAll(names.Concat(ping).ToArray(), 8000);
        }

        static string Where(Owner o, double ms) { string near = Owner.Near(ms); return (o.Company == "" ? "" : o.Company + (o.CountryName == "" ? "" : ", registrada em: " + o.CountryName)) + (near == "" ? "" : (o.Company == "" ? "" : ". ") + "Servidor " + near); }
        const double Far = 130, SlowReply = 500, Lossy = 2;
        public static List<Item> Items(Shot s, string who)
        {
            var l = new List<Item>(); var sv = Of(s, who); string nm = who ?? "Todos os programas"; Action<Sev, string, string> add = (v, n, d) => l.Add(new Item { Locked = true, Sev = v, Name = n, Detail = d });
            var fail = s.Capture.Failed.Where(f => !f.Lan && (who == null || f.Process.Equals(who, StringComparison.OrdinalIgnoreCase))).ToList();
            if (sv.Count == 0 && fail.Count == 0) { add(Sev.Info, who == null ? "Nenhum programa falou com a internet" : who + " não falou com a internet durante a gravação", who == null ? "Repita usando o programa durante a gravação." : "Escolha outro programa da lista: alguns jogos abrem a partida por um segundo programa. Se ele não aparecer, repita a gravação com o jogo já em uso."); return l; }
            long all = Math.Max(1, sv.Sum(v => v.Down + v.Up)); var main = sv.Where(v => v.Down + v.Up >= all * .02 || v.Conns >= 3).ToList();
            var far = main.Where(v => v.Ms > Math.Max(Far, s.Ping + 100)).OrderByDescending(v => v.Down + v.Up).ToList(); var slow = main.Where(v => v.Reply > SlowReply).OrderByDescending(v => v.Reply).ToList(); var loss = main.Where(v => v.Segs >= 400 && v.Retrans >= 10 && v.RetransPct >= Lossy).OrderByDescending(v => v.RetransPct).ToList(); var dead = fail.Where(f => f.Count >= 2).ToList(); bool mine = s.Ping > 100;
            string sum = sv.Select(v => v.Ip).Distinct().Count() + " servidores, " + Util.Bytes(sv.Sum(v => v.Down)) + " recebidos e " + Util.Bytes(sv.Sum(v => v.Up)) + " enviados em " + Recorder.Say(s.Seconds) + ".";
            if (far.Count + slow.Count + loss.Count + dead.Count == 0) add(mine ? Sev.Warn : Sev.Ok, mine ? "A demora é da sua internet, não do programa" : nm + ": nenhuma demora na rede", sum + (mine ? " Até o servidor de referência a resposta já leva " + Util.Ms(s.Ping) + ". Rode o Diagnóstico." : " Se ele parece lento, a causa provável está no próprio programa ou no computador."));
            else add(Sev.Warn, loss.Count > 0 ? nm + ": a demora vem de dados perdidos no caminho" : slow.Count > 0 ? nm + ": a demora é do servidor" : dead.Count > 0 ? nm + ": há servidores que não respondem" : nm + ": a demora é a distância até o servidor", sum + (mine ? " Atenção: sua internet inteira está respondendo devagar (" + Util.Ms(s.Ping) + ")." : ""));
            foreach (var v in loss.Take(3)) add(Sev.Warn, v.Host + ": " + v.RetransPct.ToString("0.0") + "% dos dados precisaram ser reenviados", s.Capture.RetransPct >= Lossy ? "A perda aparece também em outros destinos: rode o Diagnóstico para achar o trecho." : "Os outros destinos estão normais: o problema está no caminho até este servidor.");
            foreach (var v in slow.Take(3)) add(Sev.Warn, v.Host + ": leva " + Util.Ms(v.Reply) + " para começar a responder", "O caminho até ele está normal (" + Util.Ms(v.Ms) + "). A espera acontece dentro do servidor, e não há o que corrigir neste computador.");
            foreach (var v in far.Take(3)) add(Sev.Warn, v.Host + ": " + Util.Ms(v.Ms) + " de ida e volta", "Cada ação espera esse tempo. Se o programa permite escolher região ou servidor, use um mais perto.");
            foreach (var f in dead.Take(4)) add(Sev.Warn, f.Host + ":" + f.Port + (f.Refused ? " recusou " : " não respondeu a ") + f.Count + " tentativas", f.Refused ? "O servidor respondeu, mas não aceita a conexão." : "Pode ser bloqueio no firewall, no antivírus ou no roteador, ou servidor fora do ar.");
            foreach (var g in sv.GroupBy(v => v.Host).Take(25)) { var v = g.OrderByDescending(z => z.Down + z.Up).First(); string wh = Where(v.Own, v.Ms); add(Sev.Ok, v.Host + (v.Host == v.Ip ? "" : "  " + v.Ip) + (who == null ? "  · " + Traffic.Friendly(v.Proc) : ""), (wh == "" ? "" : wh + ". ") + Util.Bytes(g.Sum(z => z.Down)) + " recebidos, " + Util.Bytes(g.Sum(z => z.Up)) + " enviados, porta " + v.Port + (v.Udp ? " UDP" : "") + (v.Ms < 0 ? ". O servidor não respondeu à medição de tempo" : "") + "."); }
            if (who != null && sv.Count > 0) { int hid = s.Servers.Count(v => v.Proc == ""); if (hid > 0) add(Sev.Ok, "Outras " + hid + " conversas curtas ficaram sem programa identificado", "Elas aparecem em “Todos”."); } return l;
        }
        public static List<Bar> Bars() { var s = Last; if (s == null) return new List<Bar>(); return Of(s, Target).Where(v => v.Ms >= 0).GroupBy(v => v.Host).Take(8).Select(g => { var v = g.First(); double t = v.Ms + Math.Max(0, v.Reply); return new Bar { Name = v.Host, Note = v.Own.Company, Value = t, Text = Util.Ms(t), Sub = v.Reply >= 0 ? "caminho " + Util.Ms(v.Ms) + ", servidor " + Util.Ms(v.Reply) : Util.Bytes(g.Sum(z => z.Down + z.Up)), Sev = v.Reply > SlowReply || v.Ms > Math.Max(Far, s.Ping + 100) ? Sev.Warn : Sev.Ok }; }).ToList(); }
        public static void Clear() { var s = Last; Last = null; if (s != null && s.Pcap != null) try { File.Delete(s.Pcap); } catch { } }
    }
}
