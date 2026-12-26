using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    public static class NetTests
    {
        static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();
        static byte[] Rand(int n) { var b = new byte[n]; Rng.GetBytes(b); return b; }

        // ---------- Ping ----------
        public static PingStats PingMany(string target, string label, int count, int intervalMs, CancellationToken ct, Func<bool> stop = null, Action<int> onSample = null)
        {
            var st = new PingStats { Target = target, Label = label };
            var tasks = new List<Task<int>>(); var sw = Stopwatch.StartNew(); IPAddress ip = IPAddress.Parse(target);
            for (int i = 0; stop == null ? i < count : !stop(); i++)
            {
                if (ct.IsCancellationRequested) break;
                tasks.Add(OnePing(ip, onSample));
                long wait = (i + 1L) * intervalMs - sw.ElapsedMilliseconds; if (wait > 0) Thread.Sleep((int)wait);
            }
            Task.WaitAll(tasks.ToArray()); ct.ThrowIfCancellationRequested();
            st.Samples = tasks.Select(t => t.Result).ToList(); Fill(st); return st;
        }
        static async Task<int> OnePing(IPAddress ip, Action<int> cb)
        {
            int v = -1;
            try { using (var p = new Ping()) { var r = await p.SendPingAsync(ip, 1500).ConfigureAwait(false); if (r.Status == IPStatus.Success) v = (int)r.RoundtripTime; } } catch { }
            if (cb != null) cb(v); return v;
        }
        static void Fill(PingStats s)
        {
            var ok = s.Samples.Where(x => x >= 0).ToList(); s.Sent = s.Samples.Count; s.Received = ok.Count; if (ok.Count == 0) return;
            s.Avg = ok.Average(); s.Min = ok.Min(); s.Max = ok.Max(); s.P95 = ok.OrderBy(x => x).ElementAt((int)((ok.Count - 1) * 0.95));
            if (ok.Count > 1) s.Jitter = Enumerable.Range(1, ok.Count - 1).Average(i => Math.Abs(ok[i] - ok[i - 1]));
        }

        public static List<string> Trace(string target, CancellationToken ct)
        {
            var ip = IPAddress.Parse(target); var buf = new byte[32];
            var hops = Enumerable.Range(1, 14).Select(ttl => Task.Run(async () =>
            {
                for (int k = 0; k < 2; k++)
                    try { using (var p = new Ping()) { var r = await p.SendPingAsync(ip, 1200, buf, new PingOptions(ttl, true)); if (r.Status == IPStatus.TtlExpired || r.Status == IPStatus.Success || r.Status == IPStatus.TimeExceeded) return Tuple.Create(ttl, r.Address.ToString(), r.Status == IPStatus.Success); } } catch { }
                return Tuple.Create(ttl, "*", false);
            })).ToArray();
            Task.WaitAll(hops); ct.ThrowIfCancellationRequested();
            var res = new List<string>(); foreach (var h in hops.Select(t => t.Result)) { res.Add(h.Item2); if (h.Item3) break; }
            while (res.Count > 0 && res[res.Count - 1] == "*") res.RemoveAt(res.Count - 1);
            return res;
        }

        /// <summary>Maior pacote que passa sem fragmentar. 1500 é o normal; 1492 é comum em PPPoE. 0 = não medido.</summary>
        public static int Mtu(string target)
        {
            var ip = IPAddress.Parse(target);
            Func<int, bool> pass = size =>
            {
                for (int i = 0; i < 2; i++) try { using (var p = new Ping()) if (p.Send(ip, 1000, new byte[size - 28], new PingOptions(64, true)).Status == IPStatus.Success) return true; } catch { }
                return false;
            };
            if (pass(1500)) return 1500; if (!pass(1200)) return 0; if (pass(1492) && !pass(1496)) return 1492;
            int lo = 1200, hi = 1500; while (hi - lo > 4) { int mid = (lo + hi) / 2; if (pass(mid)) lo = mid; else hi = mid; }
            return lo;
        }

        public static double TcpMs(IPAddress ip, int port, int timeout, out string error)
        {
            error = null;
            using (var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    var ar = s.BeginConnect(new IPEndPoint(ip, port), null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeout)) { error = "sem resposta"; return -1; }
                    s.EndConnect(ar); return sw.Elapsed.TotalMilliseconds;
                }
                catch (SocketException e) { error = e.SocketErrorCode == SocketError.ConnectionRefused ? "conexão recusada" : e.SocketErrorCode == SocketError.NetworkUnreachable ? "rede inacessível" : "falha (" + e.SocketErrorCode + ")"; return -1; }
            }
        }

        /// <summary>
        /// Pergunta quem distribui endereços na rede. É só a primeira etapa do DHCP: ninguém recebe endereço e nada muda no computador.
        /// As respostas vão em difusão para a porta 68 e são lidas da captura, sem disputar a porta com o Windows.
        /// </summary>
        public static void DhcpProbe(LinkInfo l)
        {
            try
            {
                var mac = (l.Mac ?? "").Split('-').Where(x => x != "").Select(x => Convert.ToByte(x, 16)).ToArray(); if (mac.Length != 6 || l.Ip == null || l.Vpn) return;
                var q = new byte[300]; q[0] = 1; q[1] = 1; q[2] = 6; Rand(4).CopyTo(q, 4); q[10] = 0x80; mac.CopyTo(q, 28); new byte[] { 0x63, 0x82, 0x53, 0x63, 53, 1, 1, 55, 3, 1, 3, 6, 255 }.CopyTo(q, 236);
                using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)) { s.EnableBroadcast = true; s.Bind(new IPEndPoint(IPAddress.Parse(l.Ip), 0)); for (int i = 0; i < 2; i++) s.SendTo(q, new IPEndPoint(IPAddress.Broadcast, 67)); }
            }
            catch { }
        }

        // ---------- DNS ----------
        static readonly string[] Names = { "www.google.com", "www.youtube.com", "www.netflix.com", "store.playstation.com", "www.xbox.com", "store.steampowered.com", "www.whatsapp.com", "www.globo.com", "www.mercadolivre.com.br", "www.microsoft.com", "www.instagram.com", "discord.com" };

        public static double DnsQuery(IPAddress server, string name, int timeout, out bool ok)
        {
            ok = false; var id = Rand(2); var q = new List<byte> { id[0], id[1], 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var part in name.Split('.')) { q.Add((byte)part.Length); q.AddRange(Encoding.ASCII.GetBytes(part)); }
            q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            var sw = Stopwatch.StartNew();
            try
            {
                using (var s = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.ReceiveTimeout = timeout; s.Connect(new IPEndPoint(server, 53)); s.Send(q.ToArray()); var b = new byte[4096];
                    do { int n = s.Receive(b); if (n > 12 && b[0] == id[0] && b[1] == id[1]) { int rc = b[3] & 15; ok = rc == 0 || rc == 3; return sw.Elapsed.TotalMilliseconds; } } while (sw.ElapsedMilliseconds < timeout);
                }
            }
            catch (SocketException) { }
            return sw.Elapsed.TotalMilliseconds;
        }

        public static DnsStats Dns(string server, string label, bool configured, CancellationToken ct)
        {
            var d = new DnsStats { Server = server, Label = label, Configured = configured }; var ok = new List<double>(); var ip = IPAddress.Parse(server);
            foreach (var n in Names)
            {
                ct.ThrowIfCancellationRequested(); bool good; double ms = DnsQuery(ip, n, 2000, out good); d.Sent++;
                if (good) { ok.Add(ms); if (ms > 500) d.Slow++; }
                d.Details.Add(n + ": " + (good ? Util.Ms(ms) : "falhou")); if (d.Sent == 4 && ok.Count == 0) break;
            }
            d.Ok = ok.Count; if (ok.Count > 0) { d.Avg = ok.Average(); d.Max = ok.Max(); } return d;
        }

        // ---------- Velocidade ----------
        const string Host = "https://speed.cloudflare.com/";
        /// <summary>A Cloudflare limita downloads por IP (erro 429), comum atrás de CGNAT; as demais são reserva.</summary>
        static readonly string[][] Sources = { new[] { "Cloudflare", Host + "__down?bytes=50000000" }, new[] { "CacheFly", "https://cachefly.cachefly.net/100mb.test" }, new[] { "Vultr São Paulo", "https://sao-br-ping.vultr.com/vultr.com.100MB.bin" } };
        static int source;
        static bool NextSource(int from) { return from + 1 < Sources.Length && (Interlocked.CompareExchange(ref source, from + 1, from) == from || Volatile.Read(ref source) != from); }
        const long MaxBytes = 400L * 1024 * 1024;

        public static SpeedInfo Speed(string gateway, int seconds, Action<string, double> live, CancellationToken ct)
        {
            var s = new SpeedInfo();
            try
            {
                source = 0; Light(ct); s.DownStart = Util.Now; PingStats gwLoad = null;
                s.DownMbps = Transfer(true, seconds, v => live("down", v), ct, out s.DownPing, gateway, out gwLoad, out s.Error); s.GatewayLoad = gwLoad; s.DownEnd = Util.Now; s.Source = Sources[Volatile.Read(ref source)][0];
                Thread.Sleep(400); s.UpStart = Util.Now; PingStats g2; string e2;
                s.UpMbps = Transfer(false, seconds, v => live("up", v), ct, out s.UpPing, gateway, out g2, out e2); s.GatewayLoadUp = g2; s.UpEnd = Util.Now;
                s.Ok = s.DownMbps > 0; if (s.Ok && s.UpMbps <= 0) s.Error = "upload não medido: " + e2;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { s.Error = e.Message; }
            return s;
        }

        /// <summary>Download curto numa só conexão: amostra de uso leve, para saber se há reenvio mesmo sem saturar a linha.</summary>
        static void Light(CancellationToken ct)
        {
            for (int src; ;)
            {
                src = Volatile.Read(ref source);
                try { var rq = (HttpWebRequest)WebRequest.Create(Sources[src][1]); rq.UserAgent = "NetGrid"; rq.Timeout = rq.ReadWriteTimeout = 5000; var sw = Stopwatch.StartNew(); long got = 0; int n; var b = new byte[65536]; using (var rs = rq.GetResponse()) using (var st = rs.GetResponseStream()) while ((n = st.Read(b, 0, b.Length)) > 0) if ((got += n) > 3000000 || ct.IsCancellationRequested || sw.ElapsedMilliseconds > 6000) { rq.Abort(); return; } return; }
                catch (WebException) { if (ct.IsCancellationRequested || !NextSource(src)) return; }
                catch (IOException) { return; }
            }
        }

        static double Transfer(bool down, int seconds, Action<double> live, CancellationToken ct, out PingStats ping, string gateway, out PingStats gwPing, out string error)
        {
            long total = 0; bool stop = false; string err = null; var sw = Stopwatch.StartNew();
            var payload = Rand(64 * 1024);
            var workers = Enumerable.Range(0, down ? 6 : 4).Select(i => new Thread(() =>
            {
                var buf = new byte[256 * 1024]; int fails = 0;
                while (!Volatile.Read(ref stop) && fails < 3)
                {
                    int src = Volatile.Read(ref source);
                    try
                    {
                        var rq = (HttpWebRequest)WebRequest.Create(down ? Sources[src][1] : Host + "__up");
                        rq.Proxy = WebRequest.DefaultWebProxy; rq.UserAgent = "NetGrid"; rq.Timeout = 6000; rq.ReadWriteTimeout = 6000; rq.ConnectionGroupName = (down ? "d" : "u") + i;
                        if (down)
                        {
                            using (var rs = rq.GetResponse()) using (var st = rs.GetResponseStream())
                            { int n; while (!Volatile.Read(ref stop) && (n = st.Read(buf, 0, buf.Length)) > 0) Interlocked.Add(ref total, n); if (Volatile.Read(ref stop)) rq.Abort(); }
                        }
                        else
                        {
                            rq.Method = "POST"; rq.ContentLength = 25000000; rq.AllowWriteStreamBuffering = false; rq.ServicePoint.Expect100Continue = false;
                            long left = rq.ContentLength; var st = rq.GetRequestStream();
                            while (left > 0) { if (Volatile.Read(ref stop)) { rq.Abort(); return; } int n = (int)Math.Min(left, payload.Length); st.Write(payload, 0, n); left -= n; Interlocked.Add(ref total, n); }
                            st.Close(); using (rq.GetResponse()) { }
                        }
                    }
                    catch (Exception e) { if (Volatile.Read(ref stop)) return; if (down && e is WebException && NextSource(src)) continue; fails++; err = e.Message; Thread.Sleep(150); }
                }
            }) { IsBackground = true }).ToList();
            workers.ForEach(w => w.Start());

            var pi = Task.Run(() => PingMany("1.1.1.1", "Internet com a rede ocupada", 0, 100, ct, () => Volatile.Read(ref stop)));
            var pg = gateway == null ? null : Task.Run(() => PingMany(gateway, "Roteador com a rede ocupada", 0, 100, ct, () => Volatile.Read(ref stop)));
            var pts = new List<Tuple<double, long>>();
            while (sw.Elapsed.TotalSeconds < seconds && Interlocked.Read(ref total) < MaxBytes && !ct.IsCancellationRequested && workers.Any(w => w.IsAlive))
            {
                Thread.Sleep(200); pts.Add(Tuple.Create(sw.Elapsed.TotalSeconds, Interlocked.Read(ref total)));
                int k = Math.Max(0, pts.Count - 6); if (pts.Count > 1) live((pts[pts.Count - 1].Item2 - pts[k].Item2) * 8 / 1e6 / Math.Max(0.1, pts[pts.Count - 1].Item1 - pts[k].Item1));
            }
            Volatile.Write(ref stop, true);
            ping = Safe(pi); gwPing = pg == null ? null : Safe(pg); error = err; ct.ThrowIfCancellationRequested();
            if (pts.Count < 4 || pts.Last().Item2 == 0) return 0;
            var from = pts[pts.Count / 4]; // descarta a aceleração inicial do TCP
            return (pts.Last().Item2 - from.Item2) * 8 / 1e6 / (pts.Last().Item1 - from.Item1);
        }
        static PingStats Safe(Task<PingStats> t) { try { return t.Result; } catch { return null; } }

        // ---------- NAT / UPnP ----------
        static readonly string[][] Stun = { new[] { "stun.l.google.com", "19302" }, new[] { "stun.cloudflare.com", "3478" }, new[] { "stun.sipgate.net", "3478" }, new[] { "stun.nextcloud.com", "3478" } };

        public static NatInfo Nat(LinkInfo link, List<string> route, CancellationToken ct)
        {
            var n = new NatInfo(); var maps = new List<IPEndPoint>();
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Bind(new IPEndPoint(IPAddress.Any, 0)); s.ReceiveTimeout = 1200;
                foreach (var h in Stun)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var ip = System.Net.Dns.GetHostAddresses(h[0]).First(x => x.AddressFamily == AddressFamily.InterNetwork); var m = StunQuery(s, new IPEndPoint(ip, int.Parse(h[1])));
                        if (m != null) maps.Add(m);
                    }
                    catch { }
                    if (maps.Count >= 3) break;
                }
            }
            n.UdpOk = maps.Count > 0; n.NatTested = maps.Count >= 2;
            if (n.UdpOk) n.PublicIp = maps[0].Address.ToString();
            n.Symmetric = n.NatTested && maps.Select(m => m.Port).Distinct().Count() > 1;
            n.Mapping = string.Join(", ", maps.Select(m => m.ToString()));
            try { Upnp(n, link.Ip); } catch { }
            var hops = route.Where(r => r != "*").ToList();
            // 100.64.0.0/10 é a faixa reservada a CGNAT; só vale nos primeiros saltos e fora de VPN.
            n.Cgnat = !link.Vpn && (hops.Take(4).Any(IsCgn) || IsCgn(n.RouterWanIp));
            // 192.168.x no segundo salto é outro roteador na casa; provedores usam 10.x, 172.x ou 100.64.x.
            string hop2 = route.Count > 1 ? route[1] : null; bool homeHop = hop2 != null && hop2.StartsWith("192.168.") && hop2 != link.Gateway;
            n.DoubleNat = !link.Vpn && ((IsPrivate(n.RouterWanIp) && n.RouterWanIp.StartsWith("192.168.")) || homeHop); n.SecondRouter = homeHop ? hop2 : null;
            if (IsPrivate(n.RouterWanIp) && !n.DoubleNat && !link.Vpn) n.Cgnat = true;
            if (!n.Cgnat && !n.DoubleNat && n.RouterWanIp != null && n.PublicIp != null && n.RouterWanIp != n.PublicIp && !link.Vpn && n.RouterWanIp != "0.0.0.0" && IPv4(n.RouterWanIp)) n.Cgnat = true;
            n.Summary = !n.UdpOk ? "UDP sem resposta" : n.Symmetric ? "Restrito (NAT simétrico)" : n.NatTested ? (n.Upnp && !n.Cgnat && !n.DoubleNat ? "Aberto ou moderado (UPnP ativo)" : "Moderado (provável)") : "Inconclusivo";
            return n;
        }
        static bool IPv4(string s) { IPAddress a; return IPAddress.TryParse(s, out a) && a.AddressFamily == AddressFamily.InterNetwork; }
        public static bool IsCgn(string s) { if (s == null || !IPv4(s)) return false; var b = IPAddress.Parse(s).GetAddressBytes(); return b[0] == 100 && b[1] >= 64 && b[1] < 128; }
        public static bool IsPrivate(string s) { if (s == null || !IPv4(s)) return false; var b = IPAddress.Parse(s).GetAddressBytes(); return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168); }

        static IPEndPoint StunQuery(Socket s, IPEndPoint srv)
        {
            var id = Rand(12); var q = new byte[20]; q[1] = 1; q[4] = 0x21; q[5] = 0x12; q[6] = 0xA4; q[7] = 0x42; Buffer.BlockCopy(id, 0, q, 8, 12); var b = new byte[1500];
            for (int t = 0; t < 2; t++)
            {
                s.SendTo(q, srv);
                try
                {
                    for (int k = 0; k < 4; k++)
                    {
                        EndPoint ep = new IPEndPoint(IPAddress.Any, 0); int n = s.ReceiveFrom(b, ref ep); if (n < 20 || !id.SequenceEqual(b.Skip(8).Take(12))) continue;
                        for (int p = 20; p + 4 <= n;) { int ty = b[p] << 8 | b[p + 1], ln = b[p + 2] << 8 | b[p + 3]; if (ty == 0x20 && b[p + 5] == 1) return new IPEndPoint(new IPAddress(new[] { (byte)(b[p + 8] ^ 0x21), (byte)(b[p + 9] ^ 0x12), (byte)(b[p + 10] ^ 0xA4), (byte)(b[p + 11] ^ 0x42) }), (b[p + 6] << 8 | b[p + 7]) ^ 0x2112); p += 4 + ((ln + 3) & ~3); }
                    }
                }
                catch (SocketException) { }
            }
            return null;
        }

        static void Upnp(NatInfo n, string localIp)
        {
            if (localIp == null) return; string loc = null;
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Bind(new IPEndPoint(IPAddress.Parse(localIp), 0)); s.ReceiveTimeout = 2500; var b = new byte[4096];
                foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2" })
                    s.SendTo(Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n"), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                try { while (loc == null) { int c = s.Receive(b); foreach (var line in Encoding.ASCII.GetString(b, 0, c).Split('\n')) if (line.StartsWith("location:", StringComparison.OrdinalIgnoreCase)) loc = line.Substring(9).Trim(); } } catch (SocketException) { return; }
            }
            var u = new Uri(loc); IPAddress host; if (!IPAddress.TryParse(u.Host, out host) || !IsPrivate(u.Host)) return; // só conversa com o equipamento da rede local
            var x = System.Xml.Linq.XDocument.Parse(Http(loc, null, null)); Func<System.Xml.Linq.XElement, string, string> v = (e, name) => { var c = e.Elements().FirstOrDefault(k => k.Name.LocalName == name); return c == null ? null : c.Value; };
            var dev = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "device"); if (dev != null) n.RouterName = ((v(dev, "manufacturer") ?? "") + " " + (v(dev, "modelName") ?? "")).Trim();
            foreach (var svc in x.Descendants().Where(e => e.Name.LocalName == "service"))
            {
                string t = v(svc, "serviceType") ?? ""; if (!t.Contains("WANIPConnection") && !t.Contains("WANPPPConnection")) continue;
                n.Upnp = true;
                try
                {
                    var r = Http(new Uri(u, v(svc, "controlURL")).ToString(), "\"" + t + "#GetExternalIPAddress\"", "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:GetExternalIPAddress xmlns:u=\"" + t + "\"/></s:Body></s:Envelope>");
                    var ip = System.Xml.Linq.XDocument.Parse(r).Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress"); if (ip != null && IPv4(ip.Value) && ip.Value != "0.0.0.0") { n.RouterWanIp = ip.Value; break; }
                }
                catch { }
            }
        }
        static string Http(string url, string soap, string body)
        {
            var rq = (HttpWebRequest)WebRequest.Create(url); rq.Proxy = null; rq.Timeout = 3000; rq.ReadWriteTimeout = 3000;
            if (body != null) { rq.Method = "POST"; rq.ContentType = "text/xml; charset=\"utf-8\""; rq.Headers["SOAPAction"] = soap; var d = Encoding.UTF8.GetBytes(body); rq.ContentLength = d.Length; using (var s = rq.GetRequestStream()) s.Write(d, 0, d.Length); }
            using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) return sr.ReadToEnd();
        }
    }
}
