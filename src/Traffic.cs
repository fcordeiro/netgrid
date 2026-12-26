using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>Um pacote TCP ou UDP de uma captura já normalizada. Data aponta para o conteúdo, que pode estar cortado; Size é o tamanho real.</summary>
    public struct Pk { public double T; public bool Out, Udp; public string Ip; public int Lport, Port, Off, Cap, Size; public byte[] F; }

    /// <summary>Conversa entre uma porta deste computador e um servidor.</summary>
    public class Flow { public string Proc = "", Ip, Host; public bool Udp; public int Lport, Port; public long Down, Up, PkDown, PkUp; public double First, Last; }

    public static class Traffic
    {
        /// <summary>Lê o pcap que o PcapNormalizer grava (Ethernet, resolução de nanossegundos). Rápido o bastante para um milhão de pacotes.</summary>
        public static void Read(string pcap, HashSet<string> local, Action<Pk> each, CancellationToken ct = default(CancellationToken))
        {
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(pcap), 1 << 20)))
            {
                if (r.ReadUInt32() != 0xa1b23c4d) throw new InvalidDataException("formato de captura inesperado"); r.ReadBytes(20); var names = new Dictionary<Tuple<ulong, ulong>, string>(); int n = 0;
                while (true)
                {
                    var h = r.ReadBytes(16); if (h.Length < 16) return; int cap = BitConverter.ToInt32(h, 8); if (cap < 0 || cap > 1 << 20) return; var f = r.ReadBytes(cap); if (f.Length < cap) return; if ((++n & 4095) == 0) ct.ThrowIfCancellationRequested();
                    int o = 14, et; if (cap < 34) continue; et = f[12] << 8 | f[13]; if (et == 0x8100) { et = f[16] << 8 | f[17]; o = 18; } if (et == 0x8864 && cap > 22) { et = (f[20] << 8 | f[21]) == 0x57 ? 0x86DD : 0x0800; o = 22; }
                    int proto, size, p; byte[] a, b;
                    if (et == 0x0800) { if (cap < o + 20 || (f[o + 6] & 0x1F) != 0 || f[o + 7] != 0) continue; int hl = (f[o] & 15) * 4; proto = f[o + 9]; size = (f[o + 2] << 8 | f[o + 3]) - hl; a = Cut(f, o + 12, 4); b = Cut(f, o + 16, 4); p = o + hl; }
                    else if (et == 0x86DD) { if (cap < o + 40) continue; proto = f[o + 6]; size = f[o + 4] << 8 | f[o + 5]; a = Cut(f, o + 8, 16); b = Cut(f, o + 24, 16); p = o + 40; }
                    else continue;
                    if (proto != 6 && proto != 17 || cap < p + (proto == 6 ? 14 : 8)) continue; int sp = f[p] << 8 | f[p + 1], dp = f[p + 2] << 8 | f[p + 3], hd = proto == 17 ? 8 : (f[p + 12] >> 4) * 4; string sa = Name(a, names), da = Name(b, names); bool outb = local.Contains(sa); if (!outb && !local.Contains(da) || outb && local.Contains(da)) continue;
                    each(new Pk { T = BitConverter.ToUInt32(h, 0) + BitConverter.ToUInt32(h, 4) / 1e9, Out = outb, Udp = proto == 17, Ip = outb ? da : sa, Lport = outb ? sp : dp, Port = outb ? dp : sp, F = f, Off = Math.Min(cap, p + hd), Cap = Math.Max(0, cap - p - hd), Size = Math.Max(0, size - hd) });
                }
            }
        }
        static byte[] Cut(byte[] f, int o, int n) { var b = new byte[n]; Buffer.BlockCopy(f, o, b, 0, n); return b; }
        static string Name(byte[] b, Dictionary<Tuple<ulong, ulong>, string> c) { var k = b.Length == 4 ? Tuple.Create(0UL, (ulong)BitConverter.ToUInt32(b, 0)) : Tuple.Create(BitConverter.ToUInt64(b, 0), BitConverter.ToUInt64(b, 8)); string s; if (!c.TryGetValue(k, out s)) c[k] = s = new IPAddress(b).ToString(); return s; }

        public static List<Flow> Flows(string pcap, HashSet<string> local, Func<int, double, string> tcp, Func<int, double, string> udp, CancellationToken ct = default(CancellationToken))
        {
            var d = new Dictionary<Tuple<bool, int, string, int>, Flow>(); Read(pcap, local, k =>
            {
                var key = Tuple.Create(k.Udp, k.Lport, k.Ip, k.Port); Flow f; if (!d.TryGetValue(key, out f)) d[key] = f = new Flow { Udp = k.Udp, Lport = k.Lport, Ip = k.Ip, Port = k.Port, First = k.T }; f.Last = k.T;
                if (f.Proc == "" && (f.PkUp + f.PkDown) % 16 == 0) f.Proc = (k.Udp ? udp : tcp)(k.Lport, k.T) ?? ""; if (k.Out) { f.Up += k.Size; f.PkUp++; } else { f.Down += k.Size; f.PkDown++; }
            }, ct); return d.Values.ToList();
        }

        /// <summary>Motivo pelo qual não dá para gravar agora, ou nulo.</summary>
        public static string Blocked() { return Capture.Unavailable() ?? (new DriveInfo(Path.GetTempPath().Substring(0, 1)).AvailableFreeSpace < 2L << 30 ? "Há menos de 2 GB livres no disco." : null); }

        /// <summary>Grava até o tempo acabar ou o usuário mandar parar, chamando tick a cada segundo. Devolve a captura já encerrada.</summary>
        public static string Record(Plan plan, LinkInfo link, int seconds, CaptureStats st, CancellationToken stop, Action<double> tick, out Capture cap)
        {
            string why = Blocked(); if (why != null) throw new Exception(why); if (!link.Connected) throw new Exception("O computador está sem conexão de rede."); cap = new Capture(); if (!cap.Start(link.IfIndex, plan)) throw new Exception("O Windows recusou a captura: " + cap.Error);
            try { double t0 = Util.Now; while (!stop.IsCancellationRequested && Util.Now - t0 < seconds) { double s = Util.Now - t0; Maintenance.Progress(100 * s / seconds); tick(s); double w = t0 + Math.Floor(s) + 1 - Util.Now; if (w > 0) stop.WaitHandle.WaitOne((int)(w * 1000)); } string p = cap.Finish(st, "trafego.pcap"); if (p == null) throw new Exception(cap.Error); return p; }
            finally { cap.Dispose(); }
        }
        public static string Friendly(string proc) { return string.IsNullOrEmpty(proc) ? "programa não identificado" : proc == "svchost" ? "serviços do Windows (svchost)" : proc; }
    }

    /// <summary>De quem é um endereço, pela base pública da Team Cymru, consultada por DNS. O país é o do registro, não o do servidor.</summary>
    public class Owner
    {
        public string Company = "", Country = ""; static readonly Dictionary<string, Owner> cache = new Dictionary<string, Owner>();
        public string CountryName { get { try { return Country == "" ? "" : Country == "EU" ? "União Europeia" : new RegionInfo(Country).DisplayName; } catch { return Country; } } }

        internal static string Query(IPAddress a)
        {
            var b = a.GetAddressBytes(); return b.Length == 4 ? string.Join(".", b.Reverse()) + ".origin.asn.cymru.com" : string.Join(".", b.Reverse().Select(x => (x & 15).ToString("x") + "." + (x >> 4).ToString("x"))) + ".origin6.asn.cymru.com";
        }
        /// <summary>"13335 | US | arin | 2010-07-14 | CLOUDFLARENET - Cloudflare, Inc., US" → "Cloudflare, Inc."</summary>
        public static string Clean(string s) { s = Regex.Replace(s.Split('|').Last().Trim(), @",\s*[A-Z]{2}$", ""); int i = s.IndexOf(" - ", StringComparison.Ordinal); return (i > 0 ? s.Substring(i + 3) : s).Trim(); }

        static Owner One(string ip)
        {
            IPAddress a; if (!IPAddress.TryParse(ip, out a) || Guard.Local(a)) return new Owner(); lock (cache) { Owner c; if (cache.TryGetValue(ip, out c)) return c; } int st; var o = new Owner();
            var t = Shield.Txt(Query(a), 0, out st); if (t.Count == 0) return o; var p = t[0].Split('|').Select(x => x.Trim()).ToArray(); if (p.Length < 3) return o; o.Country = p[2]; var n = Shield.Txt("AS" + p[0].Split(' ')[0] + ".asn.cymru.com", 0, out st); if (n.Count > 0) o.Company = Clean(n[0]); lock (cache) cache[ip] = o; return o;
        }
        public static Dictionary<string, Owner> Many(IEnumerable<string> ips)
        {
            var d = new Dictionary<string, Owner>(); var l = ips.Distinct().Take(60).ToList(); var t = l.Select(ip => Task.Factory.StartNew(() => { var o = One(ip); lock (d) d[ip] = o; }, TaskCreationOptions.LongRunning)).ToArray(); Task.WaitAll(t, 9000); lock (d) return l.ToDictionary(ip => ip, ip => d.ContainsKey(ip) ? d[ip] : new Owner());
        }
        /// <summary>A luz na fibra percorre 100 km de ida e volta por milissegundo: a resposta dá a distância máxima, sem adivinhar.</summary>
        public static string Near(double ms) { return ms <= 0 || ms >= 60 ? "" : "a no máximo " + (Math.Ceiling(ms) * 100).ToString("N0") + " km daqui, pelo tempo de resposta"; }
    }
}
