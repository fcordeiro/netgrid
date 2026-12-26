using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>
    /// Gravador de falhas: vigia a conexão a cada segundo, por horas, e grava só os pacotes que contam a história de uma queda.
    /// No fim, separa os minutos em volta de cada falha e descarta o resto.
    /// </summary>
    public static class Recorder
    {
        /// <summary>Uma medição por segundo. Ms: -1 = sem resposta, -2 = ainda não medido.</summary>
        public class Sample { public double T; public bool Link; public int Gw = -2, Net = -1, Dns = -2, Rssi; }
        public class Event { public double Start, End; public string Kind; public bool Open; public int Rssi; public List<string> Evidence = new List<string>(); public double Seconds { get { return Math.Max(1, End - Start); } } }
        public class Note { public double T; public string Text; }
        public class Session
        {
            public double Start, End; public List<Sample> Samples = new List<Sample>(); public List<Event> Events = new List<Event>(); public List<Note> Notes = new List<Note>();
            public CaptureStats Capture = new CaptureStats(); public LinkInfo Link = new LinkInfo(); public string Pcap, Machine = Environment.MachineName;
            public double Watched { get { double s = 0; for (int i = 1; i < Samples.Count; i++) s += Math.Min(Gap, Samples[i].T - Samples[i - 1].T); return s; } }
        }

        public const double Gap = 15;      // mais que isso sem medir = computador suspenso, não queda
        const int Good = 3;                // respostas boas seguidas que encerram uma falha
        const double Around = 120;         // segundos guardados antes e depois de cada falha
        const double MaxHours = 24;
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);

        static Session now; static Capture cap; static readonly object gate = new object();
        public static Session Last { get; private set; }
        public static bool Running { get { return now != null; } }

        /// <summary>Cópia do que foi medido até agora, para a tela.</summary>
        public static Session Snapshot() { var s = now; if (s == null) return Last; lock (gate) { var c = new Session { Start = s.Start, End = Util.Now, Samples = s.Samples.ToList(), Notes = s.Notes.ToList(), Link = s.Link }; c.Events = Detect(c.Samples); return c; } }

        // ---------- interpretação ----------
        /// <summary>O trecho mais próximo do computador que falhou é a causa; o que vem depois dele é consequência.</summary>
        static string State(Sample s, bool gwAnswers, double slow)
        {
            if (s.Net < 0) return !s.Link ? "placa" : gwAnswers && s.Gw == -1 ? "roteador" : gwAnswers && s.Gw >= 0 ? "provedor" : "internet";
            return s.Dns == -1 ? "dns" : s.Net > slow ? "lento" : null;
        }
        static readonly string[] Order = { "placa", "roteador", "provedor", "internet", "dns", "lento" };

        public static List<Event> Detect(List<Sample> l)
        {
            var o = new List<Event>(); if (l.Count == 0) return o; bool gw = l.Any(s => s.Gw >= 0); // roteador que nunca respondeu a ping não pode ser acusado de parar
            var ok = l.Where(s => s.Net >= 0).Select(s => s.Net).OrderBy(v => v).ToList(); double slow = Math.Max(250, ok.Count == 0 ? 0 : 4.0 * ok[ok.Count / 2]);
            Event e = null; var seen = new Dictionary<string, int>(); int fine = 0; double prev = l[0].T;
            Action<bool> close = open =>
            {
                if (e == null) return; e.Open = open; Func<string, int> n = k => { int v; return seen.TryGetValue(k, out v) ? v : 0; };
                e.Kind = Order.FirstOrDefault(k => n(k) >= (k == "lento" ? 5 : k == "dns" ? 6 : 2)); int hard = Order.Take(4).Sum(n); if (e.Kind != null && !(hard < 3 && Array.IndexOf(Order, e.Kind) < 4)) o.Add(e); e = null; seen.Clear(); fine = 0;
            };
            foreach (var s in l)
            {
                if (s.T - prev > Gap) close(false); prev = s.T; string st = State(s, gw, slow);
                if (st == null) { if (e != null && ++fine >= Good) close(false); continue; }
                fine = 0; if (e == null) e = new Event { Start = s.T, End = s.T }; e.End = s.T; int c; seen.TryGetValue(st, out c); seen[st] = c + 1; if (s.Rssi != 0 && (e.Rssi == 0 || s.Rssi < e.Rssi)) e.Rssi = s.Rssi;
            }
            close(true); return o;
        }

        public static string Say(double sec) { var t = TimeSpan.FromSeconds(Math.Round(sec)); return t.TotalHours >= 1 ? (int)t.TotalHours + " h " + t.Minutes + " min" : t.TotalMinutes >= 1 ? t.Minutes + " min" + (t.Seconds > 0 ? " " + t.Seconds + " s" : "") : t.Seconds + " s"; }
        public static DateTime Clock(double epoch) { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(epoch).ToLocalTime(); }
        public static string What(string k) { return k == "placa" ? "O computador perdeu a conexão com a rede" : k == "roteador" ? "O roteador parou de responder" : k == "provedor" ? "A internet caiu, com o roteador funcionando" : k == "internet" ? "A internet parou de responder" : k == "dns" ? "O DNS parou de responder" : "A conexão ficou muito lenta"; }
        static string Fix(string k, bool wifi)
        {
            return k == "placa" ? (wifi ? "O Wi-Fi se desconectou. Teste mais perto do roteador ou com cabo e atualize o driver da placa." : "O cabo ou a porta perdeu contato. Troque o cabo, teste outra porta e veja se o roteador reiniciou no horário.") : k == "roteador" ? "O problema está entre o computador e o roteador. " + (wifi ? "Repita com cabo: se não cair, é o Wi-Fi; se cair, é o roteador." : "Troque o cabo e a porta. Se continuar, o roteador pode estar travando ou superaquecendo.") : k == "provedor" ? "A falha está no modem ou na rede do provedor. Envie este resultado a ele, com os horários." : k == "internet" ? "O roteador não responde a este tipo de teste, então não dá para saber se a falha é dele ou do provedor." : k == "dns" ? "Em Ferramentas, use “Definir DNS” para trocar de servidor." : "Veja se alguém baixava ou enviava arquivos no horário. O Diagnóstico mede quanto a conexão piora sob uso.";
        }
        static bool Cut(Event e) { return e.Kind != "lento" && e.Kind != "dns"; }

        public static string Headline(Session s)
        {
            int n = s.Events.Count(Cut), o = s.Events.Count - n; string t = Say(s.Watched); if (n + o == 0) return "Nenhuma falha em " + t + " de vigia";
            return (n == 0 ? "Nenhuma queda" : n == 1 ? "1 queda" : n + " quedas") + (o == 0 ? "" : n == 0 ? ", mas " + o + (o == 1 ? " momento ruim" : " momentos ruins") : " e " + o + (o == 1 ? " momento ruim" : " momentos ruins")) + " em " + t + " de vigia";
        }

        /// <summary>Resultado em linhas: conclusão, cada falha com horário e o que os pacotes mostram.</summary>
        public static List<Item> Items(Session s)
        {
            var l = new List<Item>(); double off = s.Events.Where(Cut).Sum(e => e.Seconds); var top = s.Events.GroupBy(e => e.Kind).OrderByDescending(g => Cut(g.First())).ThenByDescending(g => g.Count()).ThenByDescending(g => g.Sum(e => e.Seconds)).FirstOrDefault();
            l.Add(new Item { Locked = true, Sev = off > 0 ? Sev.Crit : s.Events.Count > 0 ? Sev.Warn : Sev.Ok, Name = Headline(s), Detail = top == null ? (s.Watched < 600 ? "A vigia foi curta. " : "") + "Se o problema vai e volta, deixe gravando até ele acontecer." : (off > 0 ? "Tempo sem conexão: " + Say(off) + ". " : "") + (s.Events.Count > 1 ? "O mais comum (" + top.Count() + " de " + s.Events.Count + "): " + What(top.Key).ToLower() + ". " : "") + Fix(top.Key, s.Link.IsWifi) });
            foreach (var e in s.Events.Take(60)) l.Add(new Item { Locked = true, Sev = Cut(e) ? Sev.Crit : Sev.Warn, Name = Clock(e.Start).ToString(Clock(s.Start).Date == Clock(s.End).Date ? "HH:mm:ss" : "dd/MM HH:mm:ss") + "  " + What(e.Kind) + (e.Open ? ", e ainda não tinha voltado" : "") + " · " + Say(e.Seconds), Detail = string.Join(". ", e.Evidence) });
            if (s.Events.Count > 60) l.Add(new Item { Locked = true, Name = "Mais " + (s.Events.Count - 60) + " falhas não listadas" });
            foreach (var f in Findings(s)) l.Add(new Item { Locked = true, Sev = f.Severity, Name = f.Title, Detail = f.What + " " + f.Fix + " (" + string.Join("; ", f.Evidence.Take(4)) + ")" });
            foreach (var n in s.Notes.Take(40)) l.Add(new Item { Locked = true, Name = Clock(n.T).ToString("HH:mm:ss") + "  " + n.Text });
            return l;
        }
        static List<Finding> Findings(Session s)
        {
            if (!s.Capture.Ran) return new List<Finding>(); var r = new Report { Capture = s.Capture, Link = s.Link }; // sem internet, falhas de conexão e de DNS são consequência da queda
            if (s.Events.Any(Cut)) { var c = s.Capture; r.Capture = new CaptureStats { Ran = true, Conflicts = c.Conflicts, DhcpServers = c.DhcpServers }; }
            Diagnosis.Traffic(r, (sv, h, id, t, w, e, f, cf, ev) => r.Findings.Add(new Finding { Severity = sv, Where = h, Id = id, Title = t, What = w.Replace("durante o teste", "durante a vigia"), Effect = e, Fix = f, Confidence = cf, Evidence = ev.Where(x => x != null).ToList() }), 0); return r.Findings;
        }

        /// <summary>Junta à falha o que a rede mostrou naquele momento.</summary>
        public static void Explain(Event e, List<Tshark.NetMark> marks, List<Note> notes)
        {
            var m = marks.Where(x => x.T >= e.Start - 5 && x.T <= e.End + 10).ToList(); int ask = m.Count(x => x.Kind == "arp?" && x.T <= e.End), ans = m.Count(x => x.Kind == "arp!" && x.T >= e.Start && x.T <= e.End);
            if (ask >= 2 && ans == 0) e.Evidence.Add("O computador chamou o roteador " + ask + " vezes na rede local e ninguém respondeu"); else if (e.Kind == "roteador" && ans > 0) e.Evidence.Add("O roteador ainda respondia na rede local: ele estava ligado, mas sobrecarregado ou travado");
            foreach (var d in m.Where(x => x.Kind == "dhcp" && x.Text != "").Select(x => x.Text).Distinct().Take(3)) e.Evidence.Add("Nesse momento o computador " + d);
            foreach (var n in notes.Where(x => x.T >= e.Start - 5 && x.T <= e.End + 10).Select(x => x.Text).Distinct().Take(3)) e.Evidence.Add(n);
            if (e.Rssi != 0 && e.Rssi <= -70) e.Evidence.Add("Sinal do Wi-Fi fraco: " + e.Rssi + " dBm");
        }

        // ---------- medição ----------
        static async Task<int> Ping(string ip) { if (ip == null) return -2; try { using (var p = new Ping()) { var r = await p.SendPingAsync(IPAddress.Parse(ip), 1000).ConfigureAwait(false); return r.Status == IPStatus.Success ? (int)r.RoundtripTime : -1; } } catch { return -1; } }

        public static List<Item> Watch(Action<string> log, CancellationToken ct)
        {
            Clear(); var s = new Session { Start = Util.Now, Link = NetInfo.Collect() }; string why = Capture.Unavailable();
            if (why == null && new DriveInfo(Path.GetTempPath().Substring(0, 1)).AvailableFreeSpace < 2L << 30) why = "Há menos de 2 GB livres no disco.";
            if (why == null) { var c = new Capture(); if (c.Start(s.Link.IfIndex, Plan.Watch)) { cap = c; NetTests.DhcpProbe(s.Link); } else why = "O Windows recusou a captura: " + c.Error; }
            log(why == null ? "Vigiando. Pode usar o computador normalmente e deixar esta janela minimizada." : "Vigiando sem gravar pacotes: os horários e o trecho da falha serão registrados, mas sem os detalhes. " + why);
            uint keep = SetThreadExecutionState(0x80000001); now = s; // não deixa o computador dormir enquanto vigia
            try { Loop(s, log, ct); }
            catch { now = null; Abort(); throw; }
            finally { SetThreadExecutionState(0x80000000); }
            s.End = Util.Now; try { s.Events = Detect(s.Samples); log("Montando o resultado."); Packets(s, log); } finally { Abort(); Last = s; now = null; }
            return Items(s);
        }

        static void Loop(Session s, Action<string> log, CancellationToken ct)
        {
            Task<double> dns = null; bool dnsOk = false; int lastDns = -2, k = 0, told = 0; string bssid = s.Link.Bssid, gw = s.Link.Gateway; Task<LinkInfo> look = null; double nextLook = 0;
            while (!ct.IsCancellationRequested && Util.Now - s.Start < MaxHours * 3600)
            {
                double t = Util.Now; var x = new Sample { T = t }; NetworkInterface nic = null; try { nic = NetInfo.Find(s.Link); } catch { }
                bool up = nic != null && nic.OperationalStatus == OperationalStatus.Up; if (up) try { var g = nic.GetIPProperties().GatewayAddresses.Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)); up = g != null; if (g != null) gw = g.ToString(); } catch { up = false; }
                x.Link = up; var pg = Ping(up ? gw : null); var p1 = Ping("1.1.1.1"); var p2 = Ping("8.8.8.8"); Task.WaitAll(pg, p1, p2); x.Gw = pg.Result; x.Net = p1.Result < 0 ? p2.Result : p2.Result < 0 ? p1.Result : Math.Min(p1.Result, p2.Result);
                // Redes que bloqueiam ping pareceriam fora do ar: confirma abrindo uma conexão antes de acusar.
                if (x.Net < 0) { string er; double ms = NetTests.TcpMs(IPAddress.Parse("1.1.1.1"), 443, 900, out er); if (ms >= 0) x.Net = (int)ms; }
                if (dns != null && dns.IsCompleted) { lastDns = dns.Status == TaskStatus.RanToCompletion && dnsOk ? (int)dns.Result : -1; dns = null; }
                if (x.Net < 0) lastDns = -2; // sem internet, o DNS falhar é consequência
                if (dns == null && k % 5 == 0 && x.Net >= 0 && s.Link.Dns.Count > 0) { var sv = IPAddress.Parse(s.Link.Dns[0]); dns = Task.Run(() => { bool ok; double ms = NetTests.DnsQuery(sv, "www.google.com", 2000, out ok); if (!ok) ms = NetTests.DnsQuery(sv, "www.microsoft.com", 2000, out ok); dnsOk = ok; return ms; }); }
                x.Dns = lastDns;
                if (s.Link.IsWifi && up && k % 5 == 0) try { var w = new LinkInfo { Guid = s.Link.Guid }; Wlan.Fill(w); x.Rssi = w.Rssi; if (w.Bssid != null && bssid != null && w.Bssid != bssid) lock (gate) s.Notes.Add(new Note { T = t, Text = "O Wi-Fi trocou de ponto de acesso (sinal " + w.Rssi + " dBm)" }); bssid = w.Bssid ?? bssid; } catch { }
                // A placa sumiu, ou o computador passou do cabo para o Wi-Fi: procura por onde ele está conectado agora.
                if (look != null && look.IsCompleted) { if (look.Status == TaskStatus.RanToCompletion && look.Result.Connected && look.Result.Guid != s.Link.Guid) { lock (gate) s.Notes.Add(new Note { T = t, Text = "A conexão passou para " + NetInfo.TipoLongo(look.Result) }); s.Link = look.Result; bssid = s.Link.Bssid; gw = s.Link.Gateway; } look = null; }
                if (!up && look == null && t > nextLook) { nextLook = t + 10; look = Task.Run(() => NetInfo.Collect()); }
                if (s.Samples.Count > 0 && t - s.Samples[s.Samples.Count - 1].T > Gap) lock (gate) s.Notes.Add(new Note { T = t, Text = "O computador voltou da suspensão depois de " + Say(t - s.Samples[s.Samples.Count - 1].T) });
                lock (gate) s.Samples.Add(x); k++;
                if (k % 5 == 0) { var ev = Detect(s.Samples).Where(e => !e.Open).ToList(); for (; told < ev.Count; told++) log(Clock(ev[told].Start).ToString("HH:mm:ss") + "  " + What(ev[told].Kind) + " por " + Say(ev[told].Seconds)); }
                double wait = t + 1 - Util.Now; if (wait > 0) ct.WaitHandle.WaitOne((int)(wait * 1000));
            }
        }

        static void Packets(Session s, Action<string> log)
        {
            var marks = new List<Tshark.NetMark>(); if (cap != null)
                try
                {
                    string all = cap.Finish(s.Capture, "vigia.pcap");
                    if (all == null) log(cap.Error);
                    else
                        try
                        {
                            Tshark.Analyze(all, s.Capture, new Tshark.Context { Local = Tshark.LocalIps(), Macs = Tshark.LocalMacs(), Who = cap.Who, Names = Tshark.DnsCache(), Dns = s.Link.Dns, Gateway = s.Link.Gateway, Marks = marks, Probes = new HashSet<string> { "1.1.1.1", "8.8.8.8" } }, CancellationToken.None);
                            if (s.Events.Count > 0) s.Pcap = Tshark.Slice(all, Path.Combine(Util.Session, "quedas.pcap"), Windows(s.Events));
                        }
                        finally { try { File.Delete(all); } catch { } } // o tráfego fora das falhas não é guardado
                }
                catch (Exception e) { log("Os pacotes não puderam ser analisados: " + e.Message); }
            foreach (var e in s.Events) Explain(e, marks, s.Notes);
        }
        /// <summary>Trechos a guardar, já unindo os que se encostam.</summary>
        public static List<Tuple<double, double>> Windows(List<Event> ev)
        {
            var o = new List<Tuple<double, double>>(); foreach (var e in ev.OrderBy(x => x.Start)) { double a = e.Start - Around, b = e.End + Around; if (o.Count > 0 && a <= o[o.Count - 1].Item2) o[o.Count - 1] = Tuple.Create(o[o.Count - 1].Item1, Math.Max(b, o[o.Count - 1].Item2)); else o.Add(Tuple.Create(a, b)); } return o;
        }

        /// <summary>Encerra a captura e devolve os filtros do Windows ao que eram. Também roda se o programa fechar no meio.</summary>
        public static void Abort() { var c = Interlocked.Exchange(ref cap, null); if (c != null) c.Dispose(); }
        public static void Clear() { var s = Last; Last = null; if (s != null && s.Pcap != null) try { File.Delete(s.Pcap); } catch { } }

        // ---------- arquivo para o cliente ou o provedor ----------
        public static void Save(Session s, string path)
        {
            Func<string, string> E = WebUtility.HtmlEncode; var b = new StringBuilder("<!DOCTYPE html><html lang=pt-BR><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><title>Gravador de falhas</title><style>" + ReportHtml.Css + "svg{width:100%;height:auto}</style><main>"); var it = Items(s); double span = Math.Max(1, s.End - s.Start);
            b.Append("<header><b class=mark>NETGRID</b><span>" + E("Gravador de falhas · " + s.Machine + " · " + Clock(s.Start).ToString("dd/MM/yyyy HH:mm") + " a " + Clock(s.End).ToString("dd/MM/yyyy HH:mm")) + "</span></header><h1 class=" + Cls(it[0].Sev) + ">" + E(it[0].Name) + "</h1><p class=lead>" + E(it[0].Detail) + "</p>");
            var inv = System.Globalization.CultureInfo.InvariantCulture; Func<double, string> X = t => (900 * (t - s.Start) / span).ToString("0.0", inv);
            b.Append("<svg viewBox='0 0 900 64' role=img aria-label='Linha do tempo das falhas'><rect y=20 width=900 height=4 fill='#8debff'/>"); foreach (var e in s.Events) b.Append("<rect y=6 height=32 x='" + X(e.Start) + "' width='" + Math.Max(3, 900 * e.Seconds / span).ToString("0.0", inv) + "' fill='" + (Cut(e) ? "#ff6a4d" : "#ffa63d") + "'/>"); b.Append("<text y=60 fill='#8fb3c1' font-size=14>" + Clock(s.Start).ToString("HH:mm") + "</text><text y=60 x=900 text-anchor=end fill='#8fb3c1' font-size=14>" + Clock(s.End).ToString("HH:mm") + "</text></svg>");
            if (it.Count > 1) { b.Append("<h2>O que aconteceu</h2>"); foreach (var i in it.Skip(1)) b.Append("<section class='card " + Cls(i.Sev) + "'><h3>" + E(i.Name) + "</h3>" + (string.IsNullOrEmpty(i.Detail) ? "" : "<p>" + E(i.Detail) + "</p>") + "</section>"); }
            b.Append("<p class=note>" + E("Conexão: " + NetInfo.TipoLongo(s.Link) + ". Uma medição por segundo ao roteador e a dois servidores na internet. Os horários são do relógio deste computador." + (s.Capture.Ran ? "" : " Vigia feita sem captura de pacotes.")) + "</p><footer>NetGrid " + App.Version + "</footer></main></html>"); File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
        }
        static string Cls(Sev s) { return s == Sev.Crit ? "crit" : s == Sev.Warn ? "warn" : s == Sev.Info ? "info" : "ok"; }
        public static string FileName(Session s) { return "Falhas " + s.Machine + " " + Clock(s.Start).ToString("yyyy-MM-dd HH-mm"); }
    }
}
