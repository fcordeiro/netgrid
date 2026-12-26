using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace NetGrid
{
    /// <summary>Um servidor DNS na comparação. Auto = o que a rede entrega sozinha (roteador ou provedor).</summary>
    public class DnsHost
    {
        public string Name; public List<string> V4 = new List<string>(), V6 = new List<string>(); public bool Current, Default, Auto, Live, Dead; // Live = sendo consultado; Dead = não respondeu
        public int Sent, Ok; public double Known = -1, Fresh = -1, Score = -1;
        public string Ip { get { return V4.Concat(V6).FirstOrDefault() ?? ""; } }
        public bool Good { get { return !Dead && Sent > 0 && Ok * 10 >= Sent * 9 && Known >= 0 && Fresh >= 0; } }
    }
    public class DnsState { public string Adapter = "", Label = "", Dhcp = ""; public List<string> V4 = new List<string>(), V6 = new List<string>(); public bool Auto, Encrypted, Filter, Domain, Online, CanUndo; }
    /// <summary>O que estava gravado numa placa antes da troca.</summary>
    public class DnsSaved { public string Id, Net, Ns4 = "", Pr4 = "", Ns6 = "", Pr6 = ""; }

    /// <summary>Compara servidores DNS e troca o do Windows, com conferência e volta automática.</summary>
    public static class DnsSet
    {
        public const string Factory = "8.8.8.8,8.8.4.4"; public static List<DnsHost> Rows = new List<DnsHost>(); public static DnsHost Best; public static bool Tested;

        // ---------- servidores ----------
        static DnsHost P(string n, string v4, string v6) { return new DnsHost { Name = n, V4 = v4.Split(',').ToList(), V6 = v6.Split(',').ToList() }; }
        // Só as versões sem filtro de conteúdo, para comparar iguais.
        public static List<DnsHost> Public() { return new List<DnsHost> { P("Google", "8.8.8.8,8.8.4.4", "2001:4860:4860::8888,2001:4860:4860::8844"), P("Cloudflare", "1.1.1.1,1.0.0.1", "2606:4700:4700::1111,2606:4700:4700::1001"), P("Quad9", "9.9.9.9,149.112.112.112", "2620:fe::fe,2620:fe::9"), P("OpenDNS", "208.67.222.222,208.67.220.220", "2620:119:35::35,2620:119:53::53"), P("AdGuard", "94.140.14.140,94.140.14.141", "2a10:50c0::1:ff,2a10:50c0::2:ff"), P("Control D", "76.76.2.0,76.76.10.0", "2606:1a40::,2606:1a40:1::") }; }
        static readonly Dictionary<string, string> Other = new Dictionary<string, string> { { "9.9.9.10", "Quad9 sem filtro" }, { "9.9.9.11", "Quad9 com ECS" }, { "1.1.1.2", "Cloudflare com filtro" }, { "1.1.1.3", "Cloudflare com filtro" }, { "94.140.14.14", "AdGuard com filtro" }, { "94.140.14.15", "AdGuard com filtro" }, { "208.67.222.123", "OpenDNS com filtro" }, { "208.67.220.123", "OpenDNS com filtro" } };
        public static string Label(string ip) { var p = Public().FirstOrDefault(x => x.V4.Contains(ip) || x.V6.Contains(ip)); string s; if (p != null) return p.Name; if (Other.TryGetValue(ip, out s)) return s; return ip.StartsWith("45.90.28.") || ip.StartsWith("45.90.30.") ? "NextDNS" : null; }
        static bool Private(string ip) { var b = IPAddress.Parse(ip).GetAddressBytes(); return b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && (b[1] & 240) == 16); }

        // ---------- padrão do programa ----------
        /// <returns>O endereço normalizado, ou null se não servir como servidor DNS.</returns>
        public static string Check(string s, bool v6)
        {
            IPAddress a; s = (s ?? "").Trim(); if (!IPAddress.TryParse(s, out a) || a.AddressFamily != (v6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork)) return null; if (v6) return a.IsIPv6Multicast || a.IsIPv6LinkLocal || a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.IPv6Loopback) ? null : a.ToString();
            if (s.Split('.').Length != 4) return null; var b = a.GetAddressBytes(); return b[0] == 0 || b[0] == 127 || b[0] >= 224 || s != a.ToString() ? null : s; // 010.0.0.1 seria lido em octal
        }
        public static DnsHost Default
        {
            get
            {
                var l = (Config.Get("dnsPadrao") ?? "").Split(',').Select(x => x.Trim()).ToList(); var v4 = l.Select(x => Check(x, false)).Where(x => x != null).ToList(); if (v4.Count == 0) { l.Clear(); v4 = Factory.Split(',').ToList(); }
                var v6 = l.Select(x => Check(x, true)).Where(x => x != null).ToList(); if (v6.Count == 0) { var p = Public().FirstOrDefault(x => x.V4.Contains(v4[0])); if (p != null) v6 = p.V6; } return new DnsHost { Name = Label(v4[0]) ?? "DNS padrão", V4 = v4, V6 = v6, Default = true };
            }
        }
        /// <returns>null se gravou, ou o motivo da recusa.</returns>
        public static string SaveDefault(string main, string spare, string six)
        {
            string a = Check(main, false), b = Check(spare, false), c = Check(six, true); if (a == null) return "O principal precisa ser um endereço IPv4, como 8.8.8.8."; if (!string.IsNullOrWhiteSpace(spare) && b == null) return "O reserva precisa ser um endereço IPv4 ou ficar vazio."; if (!string.IsNullOrWhiteSpace(six) && c == null) return "O IPv6 não é válido. Corrija ou deixe vazio.";
            Config.Set("dnsPadrao", string.Join(",", new[] { a, b == a ? null : b, c }.Where(x => x != null))); return null;
        }

        // ---------- situação do Windows ----------
        const string Tcp = @"SYSTEM\CurrentControlSet\Services\", Doh = @"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\";
        static string Reg(string id, bool v6, string name) { using (var k = Registry.LocalMachine.OpenSubKey(Tcp + (v6 ? "Tcpip6" : "Tcpip") + @"\Parameters\Interfaces\" + id)) return k == null ? "" : (k.GetValue(name) as string ?? "").Trim(); }
        /// <summary>Placas de cabo e Wi-Fi ligadas a uma rede com saída. VPNs ficam de fora: elas têm o próprio DNS.</summary>
        internal static List<NetworkInterface> Nics()
        {
            var hw = new HashSet<string>(Util.Wmi("SELECT DeviceID,HardwareInterface FROM MSFT_NetAdapter", @"root\StandardCimv2").Where(o => o.S("HardwareInterface") == "True").Select(o => o.S("DeviceID")), StringComparer.OrdinalIgnoreCase);
            var all = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel && n.NetworkInterfaceType != NetworkInterfaceType.Ppp && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any))).ToList();
            var ph = all.Where(n => hw.Contains(n.Id) || n.Description.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0).ToList(); if (ph.Count == 0) ph = all; IPAddress me = null; try { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.Connect("1.1.1.1", 53); me = ((IPEndPoint)s.LocalEndPoint).Address; } } catch { }
            return ph.OrderBy(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(me)) ? 0 : 1).ToList(); // a que está em uso vem primeiro
        }
        static List<string> Effective(string id, bool v6) { var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Id == id); return n == null ? new List<string>() : n.GetIPProperties().DnsAddresses.Where(a => a.AddressFamily == (v6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork) && !a.IsIPv6SiteLocal).Select(a => { if (v6) a = new IPAddress(a.GetAddressBytes()); return a.ToString(); }).ToList(); }
        static bool Encrypted(string id, string ip) { foreach (var s in new[] { "DohInterfaceSettings", "DohProfileSettings" }) using (var k = Registry.LocalMachine.OpenSubKey(Doh + id + "\\" + s + "\\" + (ip.Contains(":") ? "Doh6" : "Doh") + "\\" + ip)) if (k != null) return true; return false; }

        public static DnsState State()
        {
            var s = new DnsState { CanUndo = File.Exists(Saved) }; var n = Nics().FirstOrDefault(); if (n == null) return s; s.Online = true; s.Adapter = n.Name; s.V4 = Effective(n.Id, false); s.V6 = Effective(n.Id, true);
            s.Auto = Reg(n.Id, false, "NameServer") == "" && Reg(n.Id, false, "ProfileNameServer") == ""; s.Dhcp = Reg(n.Id, false, "DhcpNameServer"); string ip = s.V4.Concat(s.V6).FirstOrDefault(); if (ip != null) { s.Label = Label(ip) ?? (Private(ip) ? "roteador" : s.Auto ? "entregue pela rede" : ""); s.Encrypted = Encrypted(n.Id, ip); s.Filter = s.Label.Contains("com filtro") || s.Label == "NextDNS"; }
            s.Domain = Util.Wmi("SELECT PartOfDomain FROM Win32_ComputerSystem").Any(o => o.S("PartOfDomain") == "True"); return s;
        }

        public static List<DnsHost> Candidates(DnsState s)
        {
            var l = Public(); Func<string, DnsHost> at = ip => l.FirstOrDefault(x => x.V4.Contains(ip) || x.V6.Contains(ip)); var top = new List<DnsHost>();
            string cur = s.V4.Concat(s.V6).FirstOrDefault(); if (cur != null) { var h = at(cur); if (h == null) l.Insert(0, h = new DnsHost { Name = s.Label == "" ? "DNS atual" : char.ToUpper(s.Label[0]) + s.Label.Substring(1), V4 = s.V4, V6 = s.V6, Auto = s.Auto }); h.Current = true; }
            var dh = s.Dhcp.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Where(x => Check(x, false) != null).ToList(); if (!s.Auto && dh.Count > 0 && at(dh[0]) == null) l.Insert(cur == null || !l[0].Current ? 0 : 1, new DnsHost { Name = "Automático da rede", V4 = dh, Auto = true });
            var d = Default; var e = at(d.V4[0]); if (e == null) l.Insert(l[0].Current ? 1 : 0, e = new DnsHost { Name = "DNS padrão", V4 = d.V4, V6 = d.V6 }); e.Default = true; return l;
        }

        // ---------- comparação ----------
        static readonly string[] Names = { "www.google.com", "www.youtube.com", "www.netflix.com", "store.steampowered.com", "www.whatsapp.com", "www.globo.com", "www.mercadolivre.com.br", "www.microsoft.com", "www.instagram.com", "discord.com" };
        static readonly string[] Zones = { "google.com", "microsoft.com", "globo.com", "uol.com.br", "mercadolivre.com.br", "amazon.com.br", "steampowered.com", "netflix.com" };
        static readonly Random rnd = new Random();
        /// <summary>Pergunta direto ao servidor, sem passar pelo cache do Windows. Negativo = sem resposta útil.</summary>
        public static double Ask(string server, string name, bool mayMiss, int timeout = 1200)
        {
            var id = new byte[2]; lock (rnd) rnd.NextBytes(id); var q = new List<byte> { id[0], id[1], 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; foreach (var p in name.Split('.')) { q.Add((byte)p.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(p)); } q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            try
            {
                var ip = IPAddress.Parse(server); using (var s = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(new IPEndPoint(ip, 53)); var b = new byte[4096]; var w = System.Diagnostics.Stopwatch.StartNew(); s.Send(q.ToArray());
                    while (true) { int left = timeout - (int)w.ElapsedMilliseconds; if (left <= 0) return -1; s.ReceiveTimeout = left; int n = s.Receive(b); double ms = w.Elapsed.TotalMilliseconds; if (n < 12 || b[0] != id[0] || b[1] != id[1] || b[2] < 128) continue; int rc = b[3] & 15; return rc == 0 && (mayMiss || b[6] + b[7] > 0) || mayMiss && rc == 3 ? ms : -1; }
                }
            }
            catch (SocketException) { return -1; }
        }
        static double Median(List<double> l) { if (l.Count == 0) return -1; var s = l.OrderBy(x => x).ToList(); return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }
        /// <summary>Tempo que se sente no uso: sites conhecidos pesam 70%, nomes nunca vistos 30%, e cada 1% de falha custa 2 ms.</summary>
        public static double Rate(double known, double fresh, int sent, int ok) { return .7 * known + .3 * fresh + 200.0 * (sent - ok) / Math.Max(1, sent); }
        /// <summary>O mais rápido entre os confiáveis. Se o atual empata (até 3 ms ou 15%), ele fica: trocar não traria ganho.</summary>
        public static DnsHost Pick(List<DnsHost> l) { var b = l.Where(x => x.Good).OrderBy(x => x.Score).FirstOrDefault(); var c = l.FirstOrDefault(x => x.Current && x.Good); return b != null && c != null && c.Score - b.Score <= Math.Max(3, b.Score * .15) ? c : b; }

        public static void Compare(Action<string> log, CancellationToken ct)
        {
            Tested = false; Best = null; var st = State(); if (!st.Online) throw new Exception("O computador não está conectado a uma rede."); var l = Rows = Candidates(st); var known = l.ToDictionary(x => x, x => new List<double>()); var fresh = l.ToDictionary(x => x, x => new List<double>()); int turn = 0, steps = Names.Length * 3 + Zones.Length, done = 0;
            // Todos respondem à mesma pergunta em seguida, em ordem alternada: uma oscilação da rede atinge todos por igual.
            Action<string, bool, bool> ask = (name, miss, count) =>
            {
                for (int i = 0; i < l.Count; i++)
                {
                    var h = l[(i + turn) % l.Count]; if (h.Dead) continue; ct.ThrowIfCancellationRequested(); h.Live = true; double ms = Ask(h.Ip, name, miss); h.Live = false; h.Sent++; if (ms >= 0) { h.Ok++; if (count) (miss ? fresh : known)[h].Add(ms); } else if (h.Ok == 0 && h.Sent >= 3) h.Dead = true;
                    if (known[h].Count > 0) { double k = Median(known[h]), f = Median(fresh[h]); h.Known = k; h.Fresh = f; h.Score = f < 0 ? k : Rate(k, f, h.Sent, h.Ok); }
                }
                turn++; Maintenance.Progress(100.0 * ++done / steps);
            };
            for (int r = 0; r < 3; r++) foreach (var n in Names) ask(n, false, r > 0); // a primeira volta só aquece o cache de cada servidor
            foreach (var z in Zones) { string tag; lock (rnd) tag = "ng" + rnd.Next(100000, 999999) + rnd.Next(100000, 999999); ask(tag + "." + z, true, true); }
            Best = Pick(l); Tested = true; if (Best == null) throw new Exception("Nenhum servidor respondeu bem. Confira a conexão ou se um firewall bloqueia consultas DNS."); log("Recomendado: " + Best.Name + " (" + Best.Ip + "), " + Util.Ms(Best.Score) + ".");
        }

        // ---------- troca ----------
        [StructLayout(LayoutKind.Sequential)] struct Settings { public uint Version; public ulong Flags; [MarshalAs(UnmanagedType.LPWStr)] public string Domain, NameServer, SearchList; public uint Reg, RegName, Llmnr, Query; [MarshalAs(UnmanagedType.LPWStr)] public string ProfileNameServer; }
        [DllImport("iphlpapi.dll")] static extern int SetInterfaceDnsSettings(Guid nic, ref Settings s);
        [DllImport("dnsapi.dll")] static extern bool DnsFlushResolverCache();
        [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)] static extern int DnsQuery_W(string name, short type, int opt, IntPtr extra, out IntPtr res, IntPtr r);
        [DllImport("dnsapi.dll")] static extern void DnsRecordListFree(IntPtr p, int t);
        static string Saved { get { return Path.Combine(RegFix.Folder, "dns-anterior.json"); } }
        static void Write(string id, bool v6, bool profile, string value)
        {
            var s = new Settings { Version = 1, Flags = (v6 ? 1u : 0u) | (profile ? 0x200u : 2u) }; if (profile) s.ProfileNameServer = value; else s.NameServer = value; int e;
            try { e = SetInterfaceDnsSettings(new Guid(id), ref s); } catch (EntryPointNotFoundException) { throw new Exception("Esta ferramenta exige o Windows 10 versão 2004 ou mais novo."); } if (e != 0) throw new System.ComponentModel.Win32Exception(e);
        }
        static string Net(NetworkInterface n) { int ix = -1; try { ix = n.GetIPProperties().GetIPv4Properties().Index; } catch { try { ix = n.GetIPProperties().GetIPv6Properties().Index; } catch { } } return Util.Wmi("SELECT Name FROM MSFT_NetConnectionProfile WHERE InterfaceIndex=" + ix, @"root\StandardCimv2").Select(o => o.S("Name")).FirstOrDefault() ?? ""; }
        static DnsSaved Snap(NetworkInterface n) { return new DnsSaved { Id = n.Id, Net = Net(n), Ns4 = Reg(n.Id, false, "NameServer"), Pr4 = Reg(n.Id, false, "ProfileNameServer"), Ns6 = Reg(n.Id, true, "NameServer"), Pr6 = Reg(n.Id, true, "ProfileNameServer") }; }
        static void PutBack(DnsSaved s)
        {
            var now = new DnsSaved { Ns4 = Reg(s.Id, false, "NameServer"), Pr4 = Reg(s.Id, false, "ProfileNameServer"), Ns6 = Reg(s.Id, true, "NameServer"), Pr6 = Reg(s.Id, true, "ProfileNameServer") };
            if (now.Pr4 != s.Pr4) Write(s.Id, false, true, s.Pr4); if (now.Pr6 != s.Pr6) Write(s.Id, true, true, s.Pr6); if (now.Ns4 != s.Ns4) Write(s.Id, false, false, s.Ns4); if (now.Ns6 != s.Ns6) Write(s.Id, true, false, s.Ns6);
        }
        /// <summary>O Windows 11 guarda o DNS de cada rede num campo próprio. Quem já o usa continua nele; os demais usam o campo da placa.</summary>
        static void Put(DnsSaved was, bool v6, List<string> ips)
        {
            string v = string.Join(",", ips), ns = v6 ? was.Ns6 : was.Ns4, pr = v6 ? was.Pr6 : was.Pr4; if (ips.Count == 0) { if (pr != "") Write(was.Id, v6, true, ""); if (ns != "") Write(was.Id, v6, false, ""); return; }
            if (pr != "") Write(was.Id, v6, true, v); if (pr == "" || ns != "") Write(was.Id, v6, false, v);
        }
        static bool Resolves() { foreach (var n in new[] { "www.google.com", "www.microsoft.com", "www.globo.com" }) { IntPtr p; if (DnsQuery_W(n, 1, 8, IntPtr.Zero, out p, IntPtr.Zero) == 0) { DnsRecordListFree(p, 1); return true; } } return false; }
        static bool Until(Func<bool> f, int tries) { for (int i = 0; i < tries; i++) { if (f()) return true; Thread.Sleep(400); } return false; }

        /// <summary>Aplica o servidor, confere se o Windows passou a usá-lo e se os sites abrem. Se algo falhar, tudo volta.</summary>
        public static void Apply(DnsHost h, Action<string> log)
        {
            var nics = Nics(); if (nics.Count == 0) throw new Exception("O computador não está conectado a uma rede."); var v4 = h.Auto ? new List<string>() : h.V4; var v6 = new List<string>();
            if (!h.Auto) { if (v4.Count == 0) throw new Exception("Este servidor não tem endereço IPv4."); if (!Enumerable.Range(0, 3).Any(i => Ask(v4[0], Names[i], false, 2000) >= 0)) throw new Exception("O servidor " + v4[0] + " não respondeu. O DNS de um provedor costuma atender só os clientes dele. Nada foi alterado."); if (h.V6.Count > 0 && Enumerable.Range(0, 2).Any(i => Ask(h.V6[0], Names[i], false) >= 0)) v6 = h.V6; }
            var was = nics.Select(Snap).ToList(); RegFix.Secure(RegFix.Folder); string prev = File.Exists(Saved) ? File.ReadAllText(Saved) : null; File.WriteAllText(Saved, new JavaScriptSerializer().Serialize(was));
            try
            {
                foreach (var w in was) { Put(w, false, v4); Put(w, true, v6); } DnsFlushResolverCache();
                if (!h.Auto && !Until(() => was.All(w => Effective(w.Id, false).FirstOrDefault() == v4[0]), 12)) throw new Exception("O Windows não passou a usar o novo endereço. Uma política da empresa ou uma VPN pode estar no controle."); if (!Until(Resolves, 8)) throw new Exception("Os sites não abriram com o novo DNS.");
            }
            catch (Exception e) { string why = e.Message.TrimEnd('.') + "."; try { Restore(was); if (prev == null) File.Delete(Saved); else File.WriteAllText(Saved, prev); } catch (Exception x) { throw new Exception(why + " A volta ao DNS anterior também falhou: " + x.Message + " Use Desfazer a última troca."); } throw new Exception(why + " O DNS anterior foi devolvido."); }
            DnsFlushResolverCache(); log("Conferido: o Windows está usando " + (h.Auto ? "o DNS automático da rede" : string.Join(" e ", v4)) + (v6.Count > 0 ? ", também em IPv6" : "") + ", e os sites respondem.");
            if (!h.Auto && v6.Count == 0) { var left = Effective(was[0].Id, true); if (left.Count > 0) log("Atenção: a rede também entrega um DNS em IPv6 (" + left[0] + "), que o Windows pode usar. Para evitar, informe o IPv6 do seu DNS padrão."); }
        }
        static void Restore(List<DnsSaved> l) { foreach (var s in l) PutBack(s); DnsFlushResolverCache(); }
        public static void Undo(Action<string> log)
        {
            var l = new JavaScriptSerializer().Deserialize<List<DnsSaved>>(File.ReadAllText(Saved)); var nics = NetworkInterface.GetAllNetworkInterfaces().ToList(); l = l.Where(s => nics.Any(n => n.Id == s.Id)).ToList(); if (l.Count == 0) throw new Exception("A placa de rede daquela troca não está mais neste computador.");
            foreach (var s in l) if (s.Pr4 + s.Pr6 != "" && Net(nics.First(n => n.Id == s.Id)) != s.Net) throw new Exception("A troca foi feita na rede “" + s.Net + "”. Conecte-se a ela para desfazer."); // o campo por rede vale só para a rede conectada
            Restore(l); File.Delete(Saved); log(Until(Resolves, 8) ? "DNS anterior devolvido, e os sites respondem." : "DNS anterior devolvido, mas ele não está respondendo agora.");
        }
    }
}
