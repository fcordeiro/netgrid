using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NetGrid
{
    public static class NetInfo
    {
        static IPAddress LocalFor(string target)
        {
            try { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.Connect(IPAddress.Parse(target), 53); return ((IPEndPoint)s.LocalEndPoint).Address; } }
            catch { return null; }
        }

        static IPAddress Gw(NetworkInterface n)
        {
            return n.GetIPProperties().GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        }

        public static NetworkInterface Find(LinkInfo l) { return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == l.Guid); }

        public static LinkInfo Collect()
        {
            var l = new LinkInfo();
            // MSFT_NetAdapter diz com segurança o que é hardware; descrição só serve de reserva.
            var hw = new Dictionary<string, System.Management.ManagementObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Util.Wmi("SELECT * FROM MSFT_NetAdapter", @"root\StandardCimv2")) hw[o.S("DeviceID")] = o;
            Func<NetworkInterface, bool> physical = n => { System.Management.ManagementObject o; return hw.TryGetValue(n.Id, out o) ? o.S("HardwareInterface") == "True" : n.NetworkInterfaceType != NetworkInterfaceType.Tunnel && n.NetworkInterfaceType != NetworkInterfaceType.Ppp; };

            var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();
            var ip = LocalFor("1.1.1.1");
            var routed = ip == null ? null : up.FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(ip)));
            var phys = up.Where(n => physical(n) && Gw(n) != null).OrderBy(n => { try { return n.GetIPProperties().GetIPv4Properties().Index; } catch { return 9999; } }).ToList();
            NetworkInterface a = routed;
            if (routed != null && !physical(routed))
            {
                // Rota por adaptador virtual: comutador Hyper-V sobre a placa real, ou VPN.
                bool bridge = routed.Description.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!bridge) { l.Vpn = true; l.VpnName = routed.Description; if (phys.Count > 0) a = phys[0]; }
            }
            if (a == null) a = phys.FirstOrDefault();
            l.Proxy = Proxy(); l.AutoTuning = AutoTuning();
            if (a == null) { l.Kind = "Desconectado"; return l; }

            l.Connected = true; l.Adapter = a.Description; l.Name = a.Name; l.Guid = a.Id; l.LinkMbps = a.Speed / 1e6;
            l.Mac = string.Join("-", a.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            var p = a.GetIPProperties(); try { l.IfIndex = p.GetIPv4Properties().Index; } catch { try { l.IfIndex = p.GetIPv6Properties().Index; } catch { } }
            var v4 = p.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork); if (v4 != null) l.Ip = v4.Address.ToString();
            l.Ipv6 = p.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal).Select(u => u.Address.ToString()).ToList();
            var g = Gw(a); if (g != null) l.Gateway = g.ToString();
            l.Dns = p.DnsAddresses.Where(d => !d.ToString().StartsWith("fec0:")).Select(d => d.ToString()).ToList();

            System.Management.ManagementObject h; int medium = 0;
            if (hw.TryGetValue(a.Id, out h)) { medium = (int)h.D("NdisPhysicalMedium"); l.HalfDuplex = h.S("FullDuplex") == "False" && medium == 14 && h.S("OperationalSpeed") != ""; }
            string desc = a.Description.ToLowerInvariant();
            l.TetherUsb = desc.Contains("remote ndis") || desc.Contains("apple mobile") || desc.Contains("rndis");
            l.Kind = a.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || medium == 9 ? "Wi-Fi"
                : medium == 8 || a.NetworkInterfaceType == NetworkInterfaceType.Wwanpp || a.NetworkInterfaceType == NetworkInterfaceType.Wwanpp2 || l.TetherUsb ? "Móvel"
                : medium == 10 || desc.Contains("bluetooth") ? "Bluetooth" : a.NetworkInterfaceType == NetworkInterfaceType.Ethernet || a.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ? "Cabo" : "Outro";
            if (h != null) { l.DriverVersion = h.S("DriverVersionString") != "" ? h.S("DriverVersionString") : h.S("DriverVersion"); l.DriverProvider = h.S("DriverProvider"); l.DriverDate = h.S("DriverDate"); }
            if (l.IsWifi) { try { Wlan.Fill(l); } catch { l.WifiDetailsBlocked = true; } }
            return l;
        }

        static string Proxy()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")) { if (k != null && Convert.ToInt32(k.GetValue("ProxyEnable", 0)) == 1) return "" + k.GetValue("ProxyServer"); } } catch { }
            return null;
        }
        static string AutoTuning()
        {
            string[] n = { "disabled", "highlyrestricted", "restricted", "normal", "experimental" };
            foreach (var o in Util.Wmi("SELECT SettingName,AutoTuningLevelLocal FROM MSFT_NetTCPSetting WHERE SettingName='Internet'", @"root\StandardCimv2"))
            { int v = (int)o.D("AutoTuningLevelLocal"); if (o.S("AutoTuningLevelLocal") != "" && v >= 0 && v < n.Length) return n[v]; }
            return null;
        }

        public static string TipoLongo(LinkInfo l)
        {
            if (!l.Connected) return "Sem conexão";
            if (l.IsWifi) return "Wi-Fi" + (l.Band != null ? " " + l.Band : "");
            if (l.Kind == "Cabo") return "Cabo de rede (Ethernet)";
            if (l.Kind == "Móvel") return l.TetherUsb ? "Internet móvel (celular via USB)" : "Internet móvel (4G/5G)";
            return l.Kind;
        }
    }

    static class Wlan
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr r, out uint neg, out IntPtr h);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr r);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid g, int op, IntPtr r, out int size, out IntPtr data, IntPtr t);
        [DllImport("wlanapi.dll")] static extern int WlanGetNetworkBssList(IntPtr h, ref Guid g, IntPtr ssid, int bssType, bool sec, IntPtr r, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

        static string Mac(IntPtr p, int o) { var b = new byte[6]; Marshal.Copy(IntPtr.Add(p, o), b, 0, 6); return string.Join(":", b.Select(x => x.ToString("x2"))); }
        static int Chan(int mhz) { return mhz == 2484 ? 14 : mhz < 2500 ? (mhz - 2407) / 5 : mhz < 5935 ? (mhz - 5000) / 5 : (mhz - 5950) / 5; }

        public static void Fill(LinkInfo l)
        {
            uint neg; IntPtr h; if (WlanOpenHandle(2, IntPtr.Zero, out neg, out h) != 0) { l.WifiDetailsBlocked = true; return; }
            try
            {
                var g = new Guid(l.Guid); int sz; IntPtr d;
                if (WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out sz, out d, IntPtr.Zero) == 0)
                {
                    int n = Marshal.ReadInt32(d, 520); var s = new byte[Math.Min(32, Math.Max(0, n))]; Marshal.Copy(IntPtr.Add(d, 524), s, 0, s.Length);
                    l.Ssid = System.Text.Encoding.UTF8.GetString(s); l.Bssid = Mac(d, 560);
                    int phy = Marshal.ReadInt32(d, 568); l.Phy = phy == 7 ? "Wi-Fi 4 (802.11n)" : phy == 8 ? "Wi-Fi 5 (802.11ac)" : phy == 10 ? "Wi-Fi 6 (802.11ax)" : phy == 11 ? "Wi-Fi 7 (802.11be)" : phy == 6 ? "802.11g" : phy == 5 ? "802.11b" : phy == 4 ? "802.11a" : "802.11";
                    l.SignalPct = Marshal.ReadInt32(d, 576); l.RxMbps = Marshal.ReadInt32(d, 580) / 1000.0; l.TxMbps = Marshal.ReadInt32(d, 584) / 1000.0;
                    WlanFreeMemory(d);
                }
                else l.WifiDetailsBlocked = true;
                if (WlanQueryInterface(h, ref g, 8, IntPtr.Zero, out sz, out d, IntPtr.Zero) == 0) { l.Channel = Marshal.ReadInt32(d); WlanFreeMemory(d); }
                if (WlanQueryInterface(h, ref g, 0x10000102, IntPtr.Zero, out sz, out d, IntPtr.Zero) == 0) { l.Rssi = Marshal.ReadInt32(d); WlanFreeMemory(d); }
                IntPtr list; int freq = 0;
                if (WlanGetNetworkBssList(h, ref g, IntPtr.Zero, 3, false, IntPtr.Zero, out list) == 0)
                {
                    int count = Marshal.ReadInt32(list, 4); var all = new List<Tuple<string, int, int>>();
                    for (int i = 0; i < count; i++) { var e = IntPtr.Add(list, 8 + i * 360); all.Add(Tuple.Create(Mac(e, 40), Marshal.ReadInt32(e, 56), Marshal.ReadInt32(e, 92) / 1000)); }
                    WlanFreeMemory(list);
                    var me = all.FirstOrDefault(x => x.Item1 == l.Bssid);
                    if (me != null) { freq = me.Item3; l.Channel = Chan(freq); if (l.Rssi == 0) l.Rssi = me.Item2; }
                    int span = freq > 0 && freq < 2500 ? 20 : 10; // MHz; em 2,4 GHz os canais se sobrepõem
                    if (freq > 0) l.Neighbors = all.Count(x => x.Item1 != l.Bssid && x.Item1.Substring(3, 11) != l.Bssid.Substring(3, 11) && Math.Abs(x.Item3 - freq) < span && x.Item2 > -82);
                }
                else l.WifiDetailsBlocked = l.WifiDetailsBlocked || l.Ssid == null;
                if (l.Rssi == 0 && l.SignalPct > 0) l.Rssi = l.SignalPct / 2 - 100;
                l.Band = freq > 0 ? (freq < 2500 ? "2,4 GHz" : freq < 5935 ? "5 GHz" : "6 GHz") : l.Channel > 0 ? (l.Channel <= 14 ? "2,4 GHz" : "5 GHz") : null;
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
        }
    }
}
