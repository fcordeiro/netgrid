using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace NetGrid
{
    /// <summary>Tráfego sem proteção: o que qualquer um no caminho consegue ler. Senhas são detectadas, nunca guardadas nem mostradas, e a captura é apagada em seguida.</summary>
    public static class Plain
    {
        public class Hit { public string Proc = "", Host, Ip, Proto; public int Port, Count; public bool Lan, Password, Form, Cookie, Routine; }
        public class Shot { public double Seconds; public List<Hit> Hits = new List<Hit>(); public CaptureStats Capture = new CaptureStats(); }
        public const int MaxSeconds = 600; public static Shot Last; public static double Elapsed = -1;

        static readonly int[] Web = { 80, 81, 8000, 8008, 8080, 8081, 8088, 8888 }, Others = { 21, 23, 25, 110, 143, 587, 554, 8554, 1883 };
        // Windows, lojas e certificados baixam por HTTP de propósito: o conteúdo é público e conferido por assinatura digital.
        static readonly Regex Known = new Regex(@"(^|\.)(windowsupdate\.com|delivery\.mp\.microsoft\.com|download\.microsoft\.com|msftconnecttest\.com|msftncsi\.com|steamcontent\.com|steamserver\.net|steampowered\.com|akamaized\.net|epicgames\.com|digicert\.com|lencr\.org|pki\.goog|sectigo\.com|globalsign\.com|usertrust\.com|verisign\.com|gvt1\.com|apple\.com|ubuntu\.com|debian\.org)$|^(ocsp|crl)\d*\.|^(x1|r\d+|e\d+)\.(c|i|o)\.", RegexOptions.IgnoreCase);

        static readonly string[] F = { "frame.time_epoch", "ip.src", "ipv6.src", "ip.dst", "ipv6.dst", "tcp.srcport", "tcp.dstport", "http.request.method", "http.host", /* 9 */ "http.authorization", "http.cookie", "urlencoded-form.key", /* 12 */ "ftp.request.command", "ftp.request.arg", "pop.request.command", "imap.request.command", "smtp.req.command", /* 17 */ "rtsp.method", "mqtt.msgtype", "mqtt.passwd", "frame.protocols" };

        public static List<Hit> Analyze(string pcap, HashSet<string> local, Func<int, double, string> who, IDictionary<string, string> names)
        {
            var d = new Dictionary<string, Hit>(); var anon = new HashSet<string>(); string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            var args = "-n -r \"" + pcap + "\" " + string.Concat(Web.Select(p => "-d tcp.port==" + p + ",http ")) + "-Y \"http.request || ftp.request || pop.request || imap.request || smtp.req || rtsp.request || mqtt || (tcp.port == 23 && tcp.len > 0)\" -T fields -E occurrence=a -E aggregator=, " + string.Join(" ", F.Select(f => "-e " + f));
            var r = Util.Run(Tshark.Exe, args, 240000, Encoding.UTF8, line =>
            {
                var v = line.Split('\t'); if (v.Length < F.Length) return; string src = Tshark.First(v[1] != "" ? v[1] : v[2]), dst = Tshark.First(v[3] != "" ? v[3] : v[4]); if (!local.Contains(src) || local.Contains(dst)) return;
                int sp, dp; int.TryParse(Tshark.First(v[5]), out sp); int.TryParse(Tshark.First(v[6]), out dp); double t; if (!double.TryParse(v[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) { DateTime dt; if (DateTime.TryParse(v[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out dt)) t = Util.Epoch(dt); }
                string proto = null, key = src + sp + dst + dp; bool pass = false, form = false, cookie = false; string[] cmd = (v[12] + "," + v[14] + "," + v[15] + "," + v[16]).ToUpperInvariant().Split(',');
                if (v[7] != "") { proto = "HTTP"; string a = v[9].Trim().ToLowerInvariant(); pass = a.StartsWith("basic") || a.StartsWith("bearer"); cookie = v[10] != ""; form = Regex.IsMatch(v[11], "pass|senha|pwd|secret|token", RegexOptions.IgnoreCase); }
                else if (v[17] != "") { proto = "RTSP"; } else if (v[18] != "") { if (Tshark.First(v[18]) != "1" && !d.Values.Any(h => h.Proto == "MQTT" && h.Ip == dst)) return; proto = "MQTT"; pass = v[19] != ""; }
                else if (v[12] != "") { proto = "FTP"; if (cmd.Contains("USER") && v[13].Trim().ToLowerInvariant() == "anonymous") anon.Add(key); pass = cmd.Contains("PASS") && !anon.Contains(key); }
                else if (v[14] != "") { proto = "POP3"; pass = cmd.Contains("PASS"); } else if (v[15] != "") { proto = "IMAP"; pass = cmd.Contains("LOGIN"); } else if (v[16] != "") { proto = "SMTP"; pass = cmd.Contains("AUTH"); }
                else if (dp == 23) proto = "Telnet"; if (proto == null) return;
                // Com STARTTLS a conversa começa aberta e logo é protegida: saudar o servidor não expõe nada.
                if ((proto == "SMTP" || proto == "IMAP" || proto == "POP3") && !pass && !cmd.Any(c => c == "MAIL" || c == "RETR" || c == "LIST" || c == "SELECT" || c == "FETCH" || c == "UID")) return;
                string proc = who(sp, t) ?? "", host = Tshark.First(v[8]).Split(':')[0], n; if (proc == me) return; if (host == "") host = names.TryGetValue(dst, out n) ? n : dst; if (host.StartsWith("[")) host = dst; bool lan = Tshark.Lan(dst); string k = proc + "|" + proto + "|" + host + "|" + dp; Hit x; if (!d.TryGetValue(k, out x)) d[k] = x = new Hit { Proc = proc, Proto = proto, Host = host, Ip = dst, Port = dp, Lan = lan, Routine = proto == "HTTP" && !lan && Known.IsMatch(host) };
                x.Count++; x.Password |= pass; x.Form |= form; x.Cookie |= cookie; if (pass || form) x.Routine = false;
            }, CancellationToken.None, Tshark.Env, false);
            if (r.Code != 0 && d.Count == 0) throw new Exception("tshark: " + r.Err.Trim()); return d.Values.OrderByDescending(Level).ThenByDescending(h => h.Count).ToList();
        }

        public static Sev Level(Hit h) { return h.Routine ? Sev.Ok : h.Password || h.Form || h.Proto == "Telnet" ? (h.Lan ? Sev.Warn : Sev.Crit) : h.Lan ? Sev.Info : h.Cookie || h.Proto != "HTTP" ? Sev.Warn : Sev.Info; }

        public static List<Item> Run(Action<string> log, CancellationToken ct)
        {
            Last = null; var s = new Shot(); var link = NetInfo.Collect(); Capture cap; string p; log("Observando. Use os programas e sites que você quer conferir, inclusive a página do roteador, das câmeras ou o e-mail.");
            try { p = Traffic.Record(new Plan { Snap = 1514, Filters = Web.Concat(Others).Select(n => "NetGridP" + n + " -t TCP -p " + n).Concat(new[] { "NetGridDns -p 53" }).ToArray() }, link, MaxSeconds, s.Capture, ct, x => Elapsed = x, out cap); }
            catch (Exception e) when (e.Message.StartsWith("A captura terminou sem nenhum")) { s.Seconds = s.Capture.Seconds; Last = s; return Items(s); } finally { Elapsed = -1; }
            try { log("Analisando"); s.Seconds = s.Capture.Seconds; s.Hits = Analyze(p, Tshark.LocalIps(), cap.Who, Tshark.DnsCache()); } finally { try { File.Delete(p); } catch { } } // pode conter senhas: não fica no disco
            Last = s; return Items(s);
        }

        static string Fix(Hit h)
        {
            return h.Proto == "HTTP" ? (h.Lan ? "É um aparelho da sua rede (roteador, câmera, impressora). Se ele oferecer HTTPS nas configurações, ative. Evite entrar nele por Wi-Fi público ou de visitantes." : "Tente o mesmo endereço com https:// e ative no navegador a opção “sempre usar conexões seguras”.") : h.Proto == "FTP" ? "Peça a quem administra o servidor o acesso por SFTP ou FTPS." : h.Proto == "Telnet" ? "Troque por SSH e desative o Telnet no aparelho." : h.Proto == "RTSP" ? "É vídeo de câmera. Aceitável dentro de casa; de fora, use VPN." : h.Proto == "MQTT" ? "É automação residencial. Ative TLS (porta 8883) no servidor MQTT." : "No programa de e-mail, ative SSL/TLS na conta (portas 993, 995 e 465).";
        }
        static string Say(int n) { return n + (n == 1 ? " vez" : " vezes"); }
        public static List<Item> Items(Shot s)
        {
            var l = new List<Item>(); Action<Sev, string, string> add = (v, n, d) => l.Add(new Item { Locked = true, Sev = v, Name = n, Detail = d }); var bad = s.Hits.Where(h => !h.Routine).ToList(); int pw = bad.Count(h => h.Password || h.Form), rt = s.Hits.Count - bad.Count; string t = Recorder.Say(s.Seconds);
            if (bad.Count == 0) add(Sev.Ok, "Nenhum tráfego exposto em " + t, "O que os programas trocaram nas portas observadas estava protegido ou era público. Se quiser conferir um site ou aparelho, repita usando-o durante a gravação.");
            else add(bad.Max(h => Level(h)), pw > 0 ? (pw == 1 ? "Uma senha ou chave de acesso trafegou sem proteção" : pw + " acessos com senha trafegaram sem proteção") : bad.Count == 1 ? "1 conversa sem criptografia" : bad.Count + " conversas sem criptografia", pw > 0 ? "Quem estiver no caminho, como em um Wi-Fi público, consegue ler. Troque as senhas usadas nesses acessos depois de corrigir." : "O conteúdo pode ser lido por quem estiver no caminho. Nenhuma senha foi vista.");
            foreach (var h in bad.Take(40)) { bool acc = h.Password || h.Form; add(Level(h), Traffic.Friendly(h.Proc) + " → " + h.Host + (h.Lan ? " (rede local)" : "") + " por " + h.Proto + (acc ? ": senha ou chave exposta" : ""), (h.Form ? "Um formulário com campo de senha foi enviado aberto. " : h.Cookie && !h.Password ? "A identificação da sua sessão (cookie) vai aberta. " : "") + "Visto " + Say(h.Count) + ", porta " + h.Port + ". " + (h.Proc == "" ? "A conexão durou pouco demais para saber qual programa a abriu. " : "") + Fix(h)); }
            if (rt > 0) add(Sev.Ok, "Downloads comuns do sistema: " + rt + (rt == 1 ? " destino" : " destinos"), "Windows, lojas de jogos e certificados usam HTTP de propósito. Os arquivos são públicos e conferidos por assinatura digital. " + string.Join(", ", s.Hits.Where(h => h.Routine).Take(6).Select(h => h.Host)) + ".");
            add(Sev.Ok, "O que foi observado", "Sites (HTTP), FTP, Telnet, e-mail, câmeras (RTSP) e automação (MQTT) nas portas usuais. As senhas não foram mostradas nem guardadas, e a gravação já foi apagada."); return l;
        }
        public static List<Bar> Bars() { var s = Last; if (s == null) return new List<Bar>(); return s.Hits.Where(h => !h.Routine).Take(6).Select(h => new Bar { Name = h.Host, Note = Traffic.Friendly(h.Proc), Value = h.Count, Text = h.Proto, Sub = h.Password || h.Form ? "senha exposta" : Say(h.Count), Sev = Level(h) }).ToList(); }
    }
}
