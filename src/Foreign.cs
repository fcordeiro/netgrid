using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace NetGrid
{
    /// <summary>Análise de uma captura feita em outro computador, com o mesmo relatório do diagnóstico.</summary>
    public static class Foreign
    {
        /// <summary>Um aparelho visto na captura e em quantos pacotes ele aparece.</summary>
        public class Host { public string Ip; public long Packets; public double Share; public HashSet<string> Ips = new HashSet<string>(), Macs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        public class Loaded { public string Path, Name, Pcap, Gateway; public double Start, End; public List<Host> Hosts = new List<Host>(); public Report Report; public string Chosen; }
        public static string Pick, Choose; public static Loaded Last;
        const long MaxBytes = 2L << 30;

        /// <summary>O pktmon declara Wi-Fi como Ethernet: só um pcapng todo Ethernet precisa passar pelo conversor.</summary>
        static bool NeedsNormalizer(string f)
        {
            using (var r = new BinaryReader(File.OpenRead(f)))
            {
                var h = r.ReadBytes(12); if (h.Length < 12 || BitConverter.ToUInt32(h, 0) != 0x0A0D0D0A || BitConverter.ToUInt32(h, 8) != 0x1A2B3C4D) return false; r.BaseStream.Position = 0; bool eth = false;
                for (int i = 0; i < 64 && r.BaseStream.Position + 12 <= r.BaseStream.Length; i++) { uint ty = r.ReadUInt32(), len = r.ReadUInt32(); if (len < 12) break; if (ty == 1) { if (r.ReadUInt16() != 1) return false; eth = true; r.BaseStream.Position += len - 10; } else r.BaseStream.Position += len - 8; } return eth;
            }
        }
        static bool Looks(string f) { using (var s = File.OpenRead(f)) { var b = new byte[4]; if (s.Read(b, 0, 4) < 4) return false; uint m = BitConverter.ToUInt32(b, 0); return m == 0x0A0D0D0A || m == 0xa1b2c3d4 || m == 0xd4c3b2a1 || m == 0xa1b23c4d || m == 0x4d3cb2a1 || (b[0] == 0x1f && b[1] == 0x8b); } }

        public static Loaded Open(string file, CancellationToken ct)
        {
            var fi = new FileInfo(file); if (!Tshark.Available) throw new Exception("A pasta \"wireshark\" não foi encontrada ao lado do programa. Extraia o pacote completo."); if (!Looks(file)) throw new Exception("Este arquivo não é uma captura. Use .pcap, .pcapng ou .cap."); if (fi.Length > MaxBytes) throw new Exception("A captura tem mais de 2 GB. Divida o arquivo no Wireshark antes de abrir.");
            var o = new Loaded { Path = file, Name = Path.GetFileName(file), Pcap = Path.Combine(Util.Session, "recebida-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".pcap") }; if (NeedsNormalizer(file)) { var n = PcapNormalizer.Run(file, o.Pcap); if (n.Written == 0) File.Copy(file, o.Pcap, true); } else File.Copy(file, o.Pcap, true);
            Survey(o, ct); if (o.Hosts.Count == 0) { Drop(o); throw new Exception("A captura não tem tráfego de rede IP que possa ser analisado."); } return o;
        }

        /// <summary>Descobre de quem é a captura: o computador onde ela foi feita aparece em quase todos os pacotes.</summary>
        static void Survey(Loaded o, CancellationToken ct)
        {
            var n = new Dictionary<string, long>(); var macOf = new Dictionary<string, Dictionary<string, long>>(); var arp = new Dictionary<string, string>(); long all = 0; double first = 0, last = 0; var inv = System.Globalization.CultureInfo.InvariantCulture;
            var r = Util.Run(Tshark.Exe, Tshark.Safe + "-n -r \"" + o.Pcap + "\" -T fields -E occurrence=f -e frame.time_epoch -e eth.src -e ip.src -e ip.dst -e ipv6.src -e ipv6.dst -e arp.src.hw_mac -e arp.src.proto_ipv4", 240000, Encoding.UTF8, line =>
            {
                var v = line.Split('\t'); if (v.Length < 8) return; double t; if (!double.TryParse(v[0], System.Globalization.NumberStyles.Float, inv, out t)) { DateTime dt; if (DateTime.TryParse(v[0], inv, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out dt)) t = Util.Epoch(dt); } if (t > 0) { if (first == 0 || t < first) first = t; if (t > last) last = t; }
                if (v[6] != "" && v[7] != "0.0.0.0") arp[v[6].ToUpperInvariant()] = v[7]; string a = v[2] != "" ? v[2] : v[4], b = v[3] != "" ? v[3] : v[5]; if (a == "" || b == "") return; all++; long c; foreach (string ip in new[] { a, b }) { if (Skip(ip)) continue; n.TryGetValue(ip, out c); n[ip] = c + 1; }
                if (v[1] != "" && !Skip(a)) { string m = v[1].ToUpperInvariant(); Dictionary<string, long> x; if (!macOf.TryGetValue(m, out x)) macOf[m] = x = new Dictionary<string, long>(); x.TryGetValue(a, out c); if (x.Count < 5000 || c > 0) x[a] = c + 1; }
            }, ct, Tshark.Env, false);
            if (r.Code != 0 && all == 0) throw new Exception("O Wireshark não conseguiu ler o arquivo: " + r.Err.Split('\n')[0].Trim()); o.Start = first; o.End = last; if (all == 0) return;
            // A placa do roteador envia pacotes de muitos endereços; a de um computador, só dos dele.
            foreach (var kv in n.OrderByDescending(x => Tshark.Lan(x.Key) && !(o.Gateway == x.Key)).ThenByDescending(x => x.Value).Take(400))
            {
                var h = new Host { Ip = kv.Key, Packets = kv.Value, Share = 100.0 * kv.Value / all }; h.Ips.Add(kv.Key); foreach (var m in macOf.Where(m => m.Value.ContainsKey(kv.Key) && Single(m.Value.Keys))) { h.Macs.Add(m.Key.Replace(':', '-')); foreach (string ip in m.Value.Keys) h.Ips.Add(ip); } if (!o.Hosts.Any(x => x.Ips.Contains(h.Ip))) { h.Packets = h.Ips.Sum(ip => n.ContainsKey(ip) ? n[ip] : 0); h.Share = Math.Min(100, 100.0 * h.Packets / all); o.Hosts.Add(h); }
            }
            var router = macOf.Where(m => m.Value.Count > 1 && m.Value.Keys.Any(ip => !Tshark.Lan(ip))).OrderByDescending(m => m.Value.Where(x => !Tshark.Lan(x.Key)).Sum(x => x.Value)).FirstOrDefault(); string g; if (router.Key != null) { if (arp.TryGetValue(router.Key, out g)) o.Gateway = g; else { var own = router.Value.Keys.Where(Tshark.Lan).Where(ip => !ip.Contains(":")).ToList(); o.Gateway = own.Count == 1 ? own[0] : own.FirstOrDefault(ip => ip.EndsWith(".1") || ip.EndsWith(".254")); } } // sem ARP na captura: o próprio roteador costuma responder DNS
            // Quem recebeu a captura quer o computador do cliente: aparelhos da rede local vêm antes dos servidores.
            o.Hosts = o.Hosts.Where(h => h.Ip != o.Gateway || h.Share > 60).OrderByDescending(h => h.Packets * (h.Ips.Any(Tshark.Lan) ? 2 : 1)).Take(6).ToList();
        }
        /// <summary>Um IPv4 só, e IPv6 todos da mesma rede: é a placa de um aparelho. O roteador repassa endereços de todo lado.</summary>
        static bool Single(ICollection<string> ips) { return ips.Count <= 12 && ips.Count(i => !i.Contains(":")) <= 1 && ips.Where(i => i.Contains(":") && !i.StartsWith("fe80")).Select(i => BitConverter.ToUInt64(System.Net.IPAddress.Parse(i).GetAddressBytes(), 0)).Distinct().Count() <= 2; }
        static bool Skip(string ip) { return ip == "0.0.0.0" || ip == "::" || ip.EndsWith(".255") || ip.StartsWith("ff") || System.Text.RegularExpressions.Regex.IsMatch(ip, @"^(22[4-9]|23\d)\."); }

        public static Report Analyze(Loaded o, string ip, CancellationToken ct)
        {
            var h = o.Hosts.FirstOrDefault(x => x.Ip == ip) ?? o.Hosts[0]; o.Chosen = h.Ip; var r = new Report { Source = o.Name, Client = Path.GetFileNameWithoutExtension(o.Name), Start = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(o.Start), DurationSec = o.End - o.Start }; r.Link.Ip = h.Ip; r.Link.Gateway = o.Gateway; r.Link.Connected = true; var c = r.Capture; c.Seconds = r.DurationSec; c.Method = "outro computador";
            Tshark.Analyze(o.Pcap, c, new Tshark.Context { Local = h.Ips, Macs = h.Macs, Gateway = o.Gateway, Foreign = true }, ct); r.PcapPath = o.Pcap; Diagnosis.Build(r); o.Report = r; return r;
        }

        public static List<Item> Run(Action<string> log, CancellationToken ct)
        {
            if (Pick != null) { string f = Pick; Pick = null; Choose = null; Drop(Last); Last = null; log("Lendo " + Path.GetFileName(f)); var n = Open(f, ct); log("Analisando com o Wireshark"); try { Analyze(n, null, ct); } catch { Drop(n); throw; } Last = n; } else if (Last != null && Choose != null) { log("Analisando " + Choose); string ip = Choose; Choose = null; Analyze(Last, ip, ct); }
            if (Last == null) throw new Exception("Escolha primeiro o arquivo da captura."); return Items(Last);
        }
        public static List<Item> Items(Loaded o)
        {
            var r = o.Report; var c = r.Capture; var l = new List<Item> { new Item { Locked = true, Sev = r.Worst, Name = Diagnosis.Headline(r), Detail = Diagnosis.Summary(r) } }; foreach (var f in r.Findings) l.Add(new Item { Locked = true, Sev = f.Severity, Name = f.Title, Detail = f.What + " " + f.Fix + (f.Evidence.Count == 0 ? "" : " (" + string.Join("; ", f.Evidence.Take(4)) + ")") });
            l.Add(new Item { Locked = true, Name = "Resumo da captura", Detail = string.Join(" · ", Technical.Metrics(r).Select(m => m[0] + ": " + m[1] + " " + m[2])) }); return l;
        }
        public static List<Bar> Bars() { var o = Last; if (o == null) return new List<Bar>(); return o.Report.Capture.Servers.Take(6).Select(s => new Bar { Name = s.Host, Value = s.ConnectMs + Math.Max(0, s.ReplyMs), Text = Util.Ms(s.ConnectMs + Math.Max(0, s.ReplyMs)), Sub = s.ReplyMs >= 0 ? "caminho " + Util.Ms(s.ConnectMs) + ", servidor " + Util.Ms(s.ReplyMs) : s.Conns + (s.Conns == 1 ? " conexão" : " conexões"), Sev = s.ConnectMs > 400 || s.ReplyMs > 800 ? Sev.Warn : Sev.Ok }).ToList(); }
        public static void Drop(Loaded o) { if (o != null && o.Pcap != null) try { File.Delete(o.Pcap); } catch { } }
    }
}
