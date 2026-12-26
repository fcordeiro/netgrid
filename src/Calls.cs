using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>
    /// Qualidade de chamada. A voz e o vídeo são criptografados, mas quase todo programa deixa visível o cabeçalho RTP,
    /// com número de sequência e relógio. Só com eles dá para contar o que faltou e o quanto chegou irregular.
    /// </summary>
    public static class Calls
    {
        public class Stream { public uint Ssrc; public int Pt, Off, Clock; public bool Out; public List<double> T = new List<double>(); public List<long> Seq = new List<long>(); public List<uint> Ts = new List<uint>(); public long Bytes; public int Expected, Got, Cuts; public double Jitter = -1; public double Seconds { get { return T.Count < 2 ? 0 : T[T.Count - 1] - T[0]; } } public double LossPct { get { return Expected == 0 ? 0 : 100.0 * (Expected - Got) / Expected; } } public bool Audio { get { return Clock > 0 && Clock <= 48000 && Bytes / Math.Max(1, T.Count) < 500; } } }
        /// <summary>Tudo o que um programa trocou por UDP com um servidor.</summary>
        public class Talk { public string Proc = "", Ip, Host; public int Lport, Port; public long PkIn, PkOut; public double First, Last, Rtt = -1; public bool Pinged; public int Pauses; public List<Stream> Streams = new List<Stream>(); public double Seconds { get { return Last - First; } } public int Got { get { return Streams.Sum(x => x.Got); } } }
        public class Beat { public double T; public int Gw, Net; }
        public class Shot { public double Seconds; public List<Talk> Talks = new List<Talk>(); public List<Beat> Beats = new List<Beat>(); public CaptureStats Capture = new CaptureStats(); public bool Wifi; }

        // ---------- leitura do RTP ----------
        const int Probe = 300, Depth = 48; static readonly int[] Clocks = { 8000, 16000, 24000, 48000, 90000 };
        class Raw { public double T; public byte[] H; public int Size; }
        class Way { public readonly List<Raw> Wait = new List<Raw>(); public readonly List<int> Offs = new List<int>(); public readonly Dictionary<Tuple<int, uint>, Stream> Open = new Dictionary<Tuple<int, uint>, Stream>(); public int Fails; public double LastT; }

        static bool Rtp(byte[] h, int o, out int seq, out uint ts, out uint ssrc) { seq = 0; ts = ssrc = 0; if (o + 12 > h.Length || (h[o] & 0xC0) != 0x80) return false; if (h[o + 1] >= 192 && h[o + 1] <= 223) return false; /* RTCP */ seq = h[o + 2] << 8 | h[o + 3]; ts = (uint)(h[o + 4] << 24 | h[o + 5] << 16 | h[o + 6] << 8 | h[o + 7]); ssrc = (uint)(h[o + 8] << 24 | h[o + 9] << 16 | h[o + 10] << 8 | h[o + 11]); return ssrc != 0; }

        /// <summary>Acha onde o RTP começa: cada programa põe antes dele um cabeçalho próprio (o TURN usa 4 bytes; o Zoom, perto de 30).</summary>
        static bool Discover(Way w)
        {
            var seen = new Dictionary<Tuple<int, uint>, int[]>(); // último número, quantidade, seguidos, relógio andou
            var clock = new Dictionary<Tuple<int, uint>, uint>(); foreach (var r in w.Wait) for (int o = 0; o <= Depth; o++) { int q; uint ts, ss; if (!Rtp(r.H, o, out q, out ts, out ss)) continue; var k = Tuple.Create(o, ss); int[] v; if (!seen.TryGetValue(k, out v)) { seen[k] = new[] { q, 1, 0, 0 }; clock[k] = ts; continue; } int d = q - v[0] & 0xFFFF; v[1]++; if (d >= 1 && d <= 8) v[2]++; int c = (int)(ts - clock[k]); if (c > 0 && c < 90000 * 5) v[3]++; v[0] = q; clock[k] = ts; }
            bool any = false; foreach (var g in seen.Where(s => s.Value[1] >= 15 && s.Value[2] >= s.Value[1] * .7 && s.Value[3] >= s.Value[1] * .08).GroupBy(s => s.Key.Item1)) if (!w.Offs.Contains(g.Key)) { w.Offs.Add(g.Key); any = true; } return any;
        }
        static bool Take(Way w, Raw r, bool outb, bool known)
        {
            foreach (int o in w.Offs)
            {
                int q; uint ts, ss; if (!Rtp(r.H, o, out q, out ts, out ss)) continue; var k = Tuple.Create(o, ss); Stream s; if (!w.Open.TryGetValue(k, out s)) { if (known && w.Open.Count > 400) return false; w.Open[k] = s = new Stream { Ssrc = ss, Off = o, Pt = r.H[o + 1] & 127, Out = outb }; }
                long e = q; if (s.Seq.Count > 0) { long last = s.Seq[s.Seq.Count - 1]; int d = (short)(q - (int)(last & 0xFFFF)); e = last + d; } s.T.Add(r.T); s.Seq.Add(e); s.Ts.Add(ts); s.Bytes += r.Size; return true;
            }
            return false;
        }

        public static List<Talk> Read(string pcap, HashSet<string> local, Func<int, double, string> who, CancellationToken ct = default(CancellationToken))
        {
            var d = new Dictionary<Tuple<int, string, int>, Talk>(); var ways = new Dictionary<Tuple<Talk, bool>, Way>(); var stun = new Dictionary<string, double>(); var rtt = new Dictionary<Talk, List<double>>();
            Action<Way, bool> drain = (w, o) => { var l = w.Wait.ToList(); w.Wait.Clear(); foreach (var r in l) Take(w, r, o, true); };
            Traffic.Read(pcap, local, p =>
            {
                if (!p.Udp || p.Port == 53 || p.Port == 5353 || p.Port == 1900 || p.Port == 67 || p.Port == 5355 || p.Ip.StartsWith("224.") || p.Ip.StartsWith("239.") || p.Ip.EndsWith(".255") || p.Ip.StartsWith("ff")) return;
                var k = Tuple.Create(p.Lport, p.Ip, p.Port); Talk t; if (!d.TryGetValue(k, out t)) d[k] = t = new Talk { Lport = p.Lport, Ip = p.Ip, Port = p.Port, First = p.T }; t.Last = p.T; if (t.Proc == "" && (t.PkIn + t.PkOut) % 32 == 0) t.Proc = who(p.Lport, p.T) ?? "";
                var wk = Tuple.Create(t, p.Out); Way w; if (!ways.TryGetValue(wk, out w)) ways[wk] = w = new Way(); if (p.Out) t.PkOut++; else { if (t.PkIn++ > 0 && p.T - w.LastT > .3) t.Pauses++; w.LastT = p.T; }
                int o = p.Off; if (p.Cap >= 20 && p.F[o + 4] == 0x21 && p.F[o + 5] == 0x12 && p.F[o + 6] == 0xA4 && p.F[o + 7] == 0x42 && p.F[o] < 2)
                {   // o STUN mantém a chamada viva com perguntas e respostas: dá o tempo exato até o servidor
                    string id = t.GetHashCode() + BitConverter.ToString(p.F, o + 8, 12); int ty = p.F[o] << 8 | p.F[o + 1]; double at; if (p.Out && ty == 1) { if (!stun.ContainsKey(id)) stun[id] = p.T; else stun[id] = -1; } else if (!p.Out && ty == 0x101 && stun.TryGetValue(id, out at) && at > 0) { List<double> rl; if (!rtt.TryGetValue(t, out rl)) rtt[t] = rl = new List<double>(); rl.Add(1000 * (p.T - at)); stun.Remove(id); } return;
                }
                if (w.Fails >= 4 && w.Offs.Count == 0) return; // não é RTP: não gasta mais tempo com esta conversa
                int n = Math.Min(p.Cap, Depth + 12); if (n < 12) return; var h = new byte[n]; Buffer.BlockCopy(p.F, o, h, 0, n); var raw = new Raw { T = p.T, H = h, Size = p.Size }; if (w.Offs.Count > 0 && Take(w, raw, p.Out, true)) return; w.Wait.Add(raw); if (w.Wait.Count >= Probe) { if (!Discover(w)) w.Fails++; drain(w, p.Out); }
            }, ct);
            foreach (var kv in ways) { var w = kv.Value; if (w.Wait.Count >= 15) { Discover(w); drain(w, kv.Key.Item2); } foreach (var s in w.Open.Values) if (Measure(s)) kv.Key.Item1.Streams.Add(s); }
            foreach (var kv in rtt) { kv.Value.Sort(); kv.Key.Rtt = kv.Value[kv.Value.Count / 2]; } return d.Values.OrderByDescending(t => t.Got).ThenByDescending(t => t.PkIn + t.PkOut).ToList();
        }

        /// <summary>Perda pela falta na numeração e variação pela RFC 3550. Devolve falso para o que só parecia RTP.</summary>
        static bool Measure(Stream s)
        {
            if (s.T.Count < 50 || s.Seconds < 4) return false; int good = 0; for (int i = 1; i < s.Seq.Count; i++) { long d = s.Seq[i] - s.Seq[i - 1]; if (d >= 1 && d <= 8) good++; } if (good < s.Seq.Count * .7) return false;
            // Um salto enorme na numeração é o programa que recomeçou, não perda.
            var q = s.Seq.Distinct().OrderBy(v => v).ToList(); s.Got = q.Count; s.Expected = q.Count; for (int i = 1; i < q.Count; i++) { long gap = q[i] - q[i - 1] - 1; if (gap <= 0 || gap > 1000) continue; s.Expected += (int)gap; if (gap >= 3) s.Cuts++; }
            double span = 0, ticks = 0; for (int i = 1; i < s.T.Count; i++) { double dt = s.T[i] - s.T[i - 1]; int dc = (int)(s.Ts[i] - s.Ts[i - 1]); if (dt < 2 && Math.Abs(dc) < 90000 * 2) { span += dt; ticks += dc; } /* fora de ordem, o relógio volta e depois avança: somar os dois lados mantém a conta certa */ } double rate = span > 0 ? ticks / span : 0; int c = Clocks.OrderBy(v => Math.Abs(v - rate) / v).First(); if (Math.Abs(c - rate) / c < .15) s.Clock = c;
            if (s.Clock > 0) { double j = 0, sum = 0; int n = 0; uint lt = s.Ts[0]; double la = s.T[0]; for (int i = 1; i < s.T.Count; i++) { if (s.Ts[i] == lt || s.Seq[i] <= s.Seq[i - 1]) continue; double dt = s.T[i] - la, dc = (int)(s.Ts[i] - lt) / (double)s.Clock; lt = s.Ts[i]; la = s.T[i]; if (dt > 2 || dc < 0 || dc > 2) continue; j += (Math.Abs(dt - dc) - j) / 16; sum += j; n++; } if (n >= 30) s.Jitter = 1000 * sum / n; }
            return true;
        }

        // ---------- medição ----------
        public const int MaxSeconds = 1800; public static Shot Last; public static double Elapsed = -1; static List<Beat> beats = new List<Beat>();
        public static List<Beat> Live() { lock (beats) return beats.ToList(); }
        static async Task<int> Ping(string ip) { if (ip == null) return -2; try { using (var p = new System.Net.NetworkInformation.Ping()) { var r = await p.SendPingAsync(ip, 900).ConfigureAwait(false); return r.Status == System.Net.NetworkInformation.IPStatus.Success ? (int)r.RoundtripTime : -1; } } catch { return -1; } }

        public static List<Item> Run(Action<string> log, CancellationToken ct)
        {
            Last = null; lock (beats) beats.Clear(); var s = new Shot(); var link = NetInfo.Collect(); s.Wifi = link.IsWifi; Capture cap; string p; log("Gravando. Entre na chamada, ou continue nela, e peça para a outra pessoa falar. Um minuto já basta.");
            Action<double> tick = x => { Elapsed = x; var a = Ping(link.Gateway); var b = Ping("1.1.1.1"); Task.WaitAll(a, b); lock (beats) beats.Add(new Beat { T = Util.Now, Gw = a.Result, Net = b.Result }); };
            try { p = Traffic.Record(new Plan { Snap = 128, Mb = 512, Poll = 400, Filters = new[] { "NetGridUdp -t UDP" } }, link, MaxSeconds, s.Capture, ct, tick, out cap); } finally { Elapsed = -1; }
            try { log("Procurando a voz e o vídeo da chamada"); s.Seconds = s.Capture.Seconds; s.Beats = Live(); s.Talks = Read(p, Tshark.LocalIps(), cap.WhoUdp); } finally { try { File.Delete(p); } catch { } }
            foreach (var t in Found(s).Where(t => t.Rtt < 0).Take(3)) { var r = NetTests.PingMany(t.Ip, "", 8, 120, CancellationToken.None); if (r.Answered) { t.Rtt = r.Avg; t.Pinged = true; } } Last = s; return Items(s);
        }
        static List<Talk> Found(Shot s) { return s.Talks.Where(t => t.Streams.Count > 0).ToList(); }

        // Limites de uso corrente em telefonia por internet: acima deles a voz picota, embola ou atropela a do outro.
        public static Sev Rate(double loss, double jit, double rtt) { return loss >= 5 || jit >= 60 || rtt >= 400 ? Sev.Crit : loss >= 1 || jit >= 30 || rtt >= 200 ? Sev.Warn : Sev.Ok; }
        static string Word(Sev v) { return v == Sev.Crit ? "ruim" : v == Sev.Warn ? "regular" : "boa"; }
        class Sum { public string Proc; public double Loss, Jit = -1, Rtt = -1; public int Cuts, Got; public bool HasIn; public List<Talk> T; }
        static List<Sum> Sums(Shot s)
        {
            return Found(s).GroupBy(t => t.Proc).Select(g => Total(g.Key, g.ToList())).OrderByDescending(o => o.Got).ToList();
        }
        static Sum Total(string proc, List<Talk> g)
        {
            var o = new Sum { Proc = proc, T = g }; var i = g.SelectMany(t => t.Streams).Where(x => !x.Out).ToList(); o.HasIn = i.Count > 0; var a = i.Where(x => x.Audio).ToList(); var use = a.Count > 0 ? a : i; int ex = use.Sum(x => x.Expected);
            o.Loss = ex == 0 ? 0 : 100.0 * use.Sum(x => x.Expected - x.Got) / ex; o.Cuts = use.Sum(x => x.Cuts); var j = use.Where(x => x.Jitter >= 0).ToList(); if (j.Count > 0) o.Jit = j.Sum((Stream x) => x.Jitter * x.Got) / j.Sum((Stream x) => x.Got); var r = g.Where(t => t.Rtt >= 0).OrderByDescending(t => t.Got).FirstOrDefault(); if (r != null) o.Rtt = r.Rtt; o.Got = g.Sum(t => t.Got); return o;
        }
        static double Lost(List<int> v) { return v.Count < 10 ? 0 : 100.0 * v.Count(x => x < 0) / v.Count; }
        static double P90(List<int> l) { var v = l.Where(x => x >= 0).OrderBy(x => x).ToList(); return v.Count < 10 ? 0 : v[(int)(v.Count * .9)]; }
        /// <summary>Compara com as medições feitas ao mesmo tempo no roteador e na internet para dizer em que trecho está o problema.</summary>
        static string Blame(Shot s)
        {
            var gw = s.Beats.Where(b => b.Gw != -2).ToList(); bool ans = gw.Any(b => b.Gw >= 0); List<int> gwv = gw.Select(b => b.Gw).ToList(), netv = s.Beats.Select(b => b.Net).ToList();
            double lg = ans ? Lost(gwv) : 0, ln = Lost(netv); if (s.Beats.Count < 10) return "A gravação foi curta para apontar o trecho."; if (ans && (lg >= 2 || P90(gwv) > 40)) return "O problema já aparece entre o computador e o roteador. " + (s.Wifi ? "Use cabo ou chegue mais perto do roteador." : "Troque o cabo e a porta do roteador.");
            if (ln >= 2 || P90(netv) > 150) return "Até o roteador está tudo bem: o problema aparece depois dele, na internet. Veja se alguém baixa ou envia arquivos; se não, fale com o provedor."; return "Sua rede e sua internet estavam normais: o problema está no servidor da chamada ou na conexão da outra pessoa.";
        }

        public static List<Item> Items(Shot s)
        {
            var l = new List<Item>(); Action<Sev, string, string> add = (v, n, d) => l.Add(new Item { Locked = true, Sev = v, Name = n, Detail = d }); var sums = Sums(s);
            if (sums.Count == 0)
            {
                var u = s.Talks.Where(t => t.PkIn > 200 && t.PkOut > 100 && t.Port != 443 && t.Seconds > 5).OrderByDescending(t => t.PkIn).FirstOrDefault();
                if (u == null) add(Sev.Info, "Nenhuma chamada encontrada", "Repita com a chamada em andamento. Se ela já estava, a rede pode estar bloqueando o UDP: o programa usa então um caminho mais lento, e a voz atrasa. O Diagnóstico confere isso em Portas e NAT.");
                else add(Sev.Info, Traffic.Friendly(u.Proc) + " trocou dados em tempo real, mas de um jeito que não dá para medir", "Este programa esconde também a numeração dos pacotes, então a perda não aparece. Pausas de mais de 0,3 s na chegada: " + u.Pauses + " em " + Recorder.Say(u.Seconds) + "."); return l;
            }
            foreach (var o in sums)
            {
                if (!o.HasIn) { add(Sev.Info, Traffic.Friendly(o.Proc) + ": só há áudio ou vídeo saindo", "A qualidade é medida no que chega. Peça para a outra pessoa falar durante a gravação."); continue; }
                var v = Rate(o.Loss, o.Jit, o.Rtt); add(v, Traffic.Friendly(o.Proc) + ": qualidade " + Word(v), "O que chegou até você: " + o.Loss.ToString("0.0") + "% de perda" + (o.Jit < 0 ? "" : ", variação de " + Util.Ms(o.Jit)) + (o.Rtt < 0 ? "" : ", " + Util.Ms(o.Rtt) + " de ida e volta até o servidor") + ". " + (v == Sev.Ok ? "Nenhum sinal de falha na voz." : Blame(s)));
                if (o.Cuts > 0) add(o.Cuts >= 5 ? Sev.Warn : Sev.Info, o.Cuts + (o.Cuts == 1 ? " corte audível" : " cortes audíveis") + ", com 3 ou mais pacotes seguidos perdidos", "Um pacote isolado o programa disfarça; uma sequência vira silêncio ou voz robotizada.");
                foreach (var t in o.T.Take(4)) foreach (var x in t.Streams.OrderBy(z => z.Out).ThenByDescending(z => z.Got).Take(6)) add(Sev.Ok, (x.Out ? "Enviado" : "Recebido") + ": " + (x.Audio ? "voz" : x.Clock == 90000 ? "vídeo ou tela" : "mídia") + ", " + Recorder.Say(x.Seconds), (x.Out ? "Você enviou " + x.Got.ToString("N0") + " pacotes a " : x.LossPct.ToString("0.0") + "% de perda em " + x.Expected.ToString("N0") + " pacotes" + (x.Jitter < 0 ? "" : ", variação de " + Util.Ms(x.Jitter)) + ", de ") + t.Ip + ":" + t.Port + ".");
            }
            // O que enviamos é visto antes de ir ao fio: se falta número ali, foi a gravação que perdeu, não a rede.
            var sent = Found(s).SelectMany(t => t.Streams).Where(x => x.Out && x.Expected > 200).ToList(); if (sent.Count > 0 && 100.0 * sent.Sum(x => x.Expected - x.Got) / sent.Sum(x => x.Expected) > 1) add(Sev.Info, "A gravação pode ter perdido pacotes", "Até o que este computador enviou aparece com falhas. A perda real pode ser menor do que a mostrada.");
            add(Sev.Ok, "Esta é uma estimativa", "Mede o que chega ao seu computador. A voz que sai daqui só pode ser avaliada no computador da outra pessoa."); return l;
        }
        public static List<Bar> Bars()
        {
            var b = Elapsed >= 0 ? Live() : Last == null ? new List<Beat>() : Last.Beats; if (Elapsed < 0 && Last != null) { var o = Sums(Last).FirstOrDefault(x => x.HasIn); if (o != null) return new List<Bar> { new Bar { Name = "Perda", Note = "limite 1%", Value = Math.Min(1, o.Loss / 5), Text = o.Loss.ToString("0.0") + "%", Sev = Rate(o.Loss, 0, 0) }, new Bar { Name = "Variação", Note = "limite 30 ms", Value = Math.Min(1, Math.Max(0, o.Jit) / 60), Text = o.Jit < 0 ? "não medida" : Util.Ms(o.Jit), Sev = Rate(0, o.Jit, 0) }, new Bar { Name = "Ida e volta", Note = "limite 200 ms", Value = Math.Min(1, Math.Max(0, o.Rtt) / 400), Text = o.Rtt < 0 ? "sem resposta" : Util.Ms(o.Rtt), Sev = Rate(0, 0, o.Rtt) } }; }
            if (b.Count == 0) return new List<Bar>(); var last = b.Skip(Math.Max(0, b.Count - 30)).ToList(); Func<string, Func<Beat, int>, Bar> bar = (n, f) => { var v = last.Select(f).Where(x => x != -2).ToList(); int lost = v.Count(x => x < 0); var ok = v.Where(x => x >= 0).ToList(); double m = ok.Count == 0 ? 0 : ok.Average(); return new Bar { Name = n, Value = Math.Min(1, m / 400), Text = ok.Count == 0 ? "sem resposta" : Util.Ms(m), Sub = lost == 0 ? "sem perda" : lost + " de " + v.Count + " perdidas", Sev = lost * 20 >= v.Count && lost > 0 && ok.Count > 0 ? Sev.Warn : Sev.Ok, Live = Elapsed >= 0 }; }; return new List<Bar> { bar("Até o roteador", x => x.Gw), bar("Até a internet", x => x.Net) };
        }
    }
}
