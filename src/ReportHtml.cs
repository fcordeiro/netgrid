using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace NetGrid
{
    public class Section { public string Title, Note; public string[] Head; public List<string[]> Rows = new List<string[]>(); }

    /// <summary>Dados técnicos do modo avançado, usados tanto na tela quanto no HTML.</summary>
    public static class Technical
    {
        static string P(double v) { return v.ToString("0.00") + "%"; }
        public static List<Section> Sections(Report r)
        {
            var l = new List<Section>(); Func<string, string, string[], Section> add = (t, n, h) => { var s = new Section { Title = t, Note = n, Head = h }; l.Add(s); return s; };
            var c = r.Capture;
            var f = add("Filtros do Wireshark", c.Ran ? string.Format(r.Source != null ? "Captura de {0:0} s feita em {1}. {2:N0}" + " pacotes TCP, {3:N0} quadros Wi-Fi convertidos, {4:N0} duplicatas removidas." : "Captura de {0:0} s com {1}. {2:N0} pacotes TCP, {3:N0} quadros Wi-Fi convertidos, {4:N0} duplicatas removidas.", c.Seconds, c.Method, c.Tcp, c.Converted, c.Duplicates) + (c.TimedOut ? " A análise passou do tempo limite e ficou parcial; trate os números como estimativa." : c.Expected > 0 && c.Seen < c.Expected * 0.97 ? string.Format(" O arquivo guardou {0:N0} de {1:N0} pacotes ({2:0}%); trate os números como estimativa.", c.Seen, c.Expected, 100.0 * c.Seen / c.Expected) : c.Incomplete ? " A captura perdeu pacotes em alta velocidade; trate as taxas como estimativa." : c.Expected > 0 ? " Captura completa, conferida com o contador do Windows." : "") : "Análise não executada: " + c.Reason, new[] { "Filtro", "Ocorrências", "Leitura" });
            if (c.Ran)
            {
                f.Rows.Add(new[] { "tcp.analysis.retransmission", c.Retrans.ToString("N0"), P(c.RetransPct) + " dos segmentos (recebidos " + c.RetransIn + ", enviados " + c.RetransOut + ")" });
                f.Rows.Add(new[] { "tcp.analysis.window_full", (c.WindowFullByRemote + c.WindowFullByUs).ToString("N0"), "este computador sem fôlego: " + c.WindowFullByRemote + " · servidor sem fôlego: " + c.WindowFullByUs });
                f.Rows.Add(new[] { "tcp.analysis.duplicate_ack", (c.DupAckIn + c.DupAckOut).ToString("N0"), "enviados por este computador: " + c.DupAckOut + " · recebidos: " + c.DupAckIn });
                f.Rows.Add(new[] { "dns.time > 0.5", c.DnsSlow.ToString("N0"), "de " + c.DnsCount + " respostas · média " + Util.Ms(c.DnsAvg * 1000) + " · pior " + Util.Ms(c.DnsMax * 1000) });
                f.Rows.Add(new[] { "tcp.analysis.out_of_order", c.OutOfOrder.ToString("N0"), "pacotes realmente fora de ordem" });
                f.Rows.Add(new[] { "tcp.analysis.zero_window", (c.ZeroWindowOurs + c.ZeroWindowRemote).ToString("N0"), "este computador: " + c.ZeroWindowOurs + " · servidor: " + c.ZeroWindowRemote });
                f.Rows.Add(new[] { "Reenvio por fase", "", "uso leve " + P(c.IdlePct) + " · teste de velocidade " + P(c.LoadPct) });
                if (c.Peers.Count > 0) { var p = add("Quem precisou de reenvio", "Destinos com mais retransmissões e o programa responsável.", new[] { "Destino", "Programa", "Dados", "Reenvios", "Taxa" }); foreach (var x in c.Peers) p.Rows.Add(new[] { x.Host + (x.Host != x.Ip ? " (" + x.Ip + ")" : ""), x.Process, x.MBytes.ToString("0.0") + " MB", x.Retrans.ToString(), P(x.RetransPct) }); }
                if (c.SlowDnsList.Count > 0) { var d = add("Consultas DNS lentas", null, new[] { "Nome", "Servidor", "Tempo" }); foreach (var x in c.SlowDnsList) d.Rows.Add(new[] { x.Name, x.Server, x.Seconds.ToString("0.00") + " s" }); }
                if (c.Servers.Count > 0) { var d = add("Tempo de resposta por servidor", "Os mais demorados, fora do teste de velocidade. “Conexão” é a ida e volta até o servidor; “resposta” é o tempo que ele levou para começar a responder, já sem o caminho.", new[] { "Servidor", "Programa", "Conexões", "Conexão", "Resposta" }); foreach (var x in c.Servers.Take(12)) d.Rows.Add(new[] { x.Host + ":" + x.Port, x.Process, x.Conns.ToString(), Util.Ms(x.ConnectMs), x.ReplyMs < 0 ? "não medida" : Util.Ms(x.ReplyMs) }); }
                if (c.Failed.Count > 0) { var d = add("Conexões que não abriram", "Não inclui os testes do próprio NetGrid.", new[] { "Programa", "Destino", "Tentativas", "Resultado" }); foreach (var x in c.Failed) d.Rows.Add(new[] { x.Process == "" ? "não identificado" : x.Process, x.Host + ":" + x.Port + (x.Lan ? " (rede local)" : ""), x.Count.ToString(), x.Refused ? "recusada" : "sem resposta" }); }
                if (c.DnsErrors.Count > 0) { var d = add("Erros de DNS", "“O nome não existe” é comum: vem de endereço digitado errado, de bloqueador de propaganda ou de testes do navegador.", new[] { "Nome", "Servidor", "Erro", "Vezes" }); foreach (var x in c.DnsErrors) d.Rows.Add(new[] { x.Name, x.Server, x.Kind, x.Count.ToString() }); }
                if (c.DhcpServers.Count > 0 || c.Conflicts.Count > 0) { var d = add("Endereços na rede local", null, new[] { "Item", "Valor" }); foreach (var x in c.DhcpServers) d.Rows.Add(new[] { "Distribui endereços (DHCP)", x }); foreach (var x in c.Conflicts) d.Rows.Add(new[] { "IP em mais de um aparelho", x.Ip + ": " + string.Join(", ", x.Macs) }); }
            }
            if (r.Source != null) return l; var pi = add("Tempo de resposta", r.Mtu > 0 ? "MTU do caminho: " + r.Mtu + " bytes. IPv6: " + (r.Ipv6Ok ? "funciona" : "indisponível") + "." : null, new[] { "Alvo", "Respostas", "Perda", "Média", "Pior 5%", "Oscilação" });
            foreach (var x in new[] { r.Gateway }.Concat(r.Internet).Concat(new[] { r.Speed.DownPing, r.Speed.UpPing, r.Speed.GatewayLoad, r.Speed.GatewayLoadUp }).Where(x => x != null))
                pi.Rows.Add(new[] { x.Label + (x == r.Speed.DownPing || x == r.Speed.GatewayLoad ? " (download)" : x == r.Speed.UpPing || x == r.Speed.GatewayLoadUp ? " (upload)" : "") + " · " + x.Target, x.Received + "/" + x.Sent, P(x.LossPct), x.Answered ? Util.Ms(x.Avg) : "sem resposta", x.Answered ? Util.Ms(x.P95) : "", x.Answered ? Util.Ms(x.Jitter) : "" });
            var dn = add("DNS", null, new[] { "Servidor", "Endereço", "Média", "Pior", "Falhas" }); foreach (var x in r.Dns) dn.Rows.Add(new[] { x.Label, x.Server, x.Ok > 0 ? Util.Ms(x.Avg) : "sem resposta", x.Ok > 0 ? Util.Ms(x.Max) : "", (x.Sent - x.Ok) + "/" + x.Sent });
            if (r.Route.Count > 0) { var rt = add("Rota até 1.1.1.1", "* indica um equipamento que não responde a este teste, o que é comum.", new[] { "Salto", "Endereço", "Tipo" }); for (int i = 0; i < r.Route.Count; i++) rt.Rows.Add(new[] { (i + 1).ToString(), r.Route[i], r.Route[i] == "*" ? "" : NetTests.IsCgn(r.Route[i]) ? "CGNAT do provedor" : NetTests.IsPrivate(r.Route[i]) ? (i == 0 ? "roteador" : "rede privada") : "internet" }); }
            var lk = r.Link; var a = add("Placa e conexão", null, new[] { "Item", "Valor" }); Action<string, string> kv = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) a.Rows.Add(new[] { k, v }); };
            kv("Tipo", NetInfo.TipoLongo(lk)); kv("Placa", lk.Adapter); kv("Driver", (lk.DriverProvider + " " + lk.DriverVersion + (string.IsNullOrEmpty(lk.DriverDate) ? "" : " de " + lk.DriverDate)).Trim()); kv("Velocidade do link", lk.LinkMbps > 0 ? lk.LinkMbps.ToString("0") + " Mbps" : null); kv("MAC", lk.Mac); kv("IP", lk.Ip); kv("Roteador", lk.Gateway); kv("DNS", string.Join(", ", lk.Dns)); kv("IPv6", string.Join(", ", lk.Ipv6));
            if (lk.IsWifi) { kv("Rede Wi-Fi", lk.Ssid); kv("BSSID", lk.Bssid); kv("Canal", lk.Channel > 0 ? lk.Channel + " (" + lk.Band + ")" : null); kv("Padrão", lk.Phy); kv("Sinal", lk.Rssi != 0 ? lk.Rssi + " dBm (" + lk.SignalPct + "%)" : null); kv("Taxa de recepção/envio", lk.RxMbps > 0 ? lk.RxMbps.ToString("0") + "/" + lk.TxMbps.ToString("0") + " Mbps" : null); kv("Redes no mesmo canal", lk.WifiDetailsBlocked ? null : lk.Neighbors.ToString()); }
            kv("Erros da placa no teste", lk.ErrorsDelta.ToString()); kv("Ajuste automático do TCP", lk.AutoTuning); kv("NAT", r.Nat.Summary); kv("IP público", r.Nat.PublicIp); kv("Roteador (UPnP)", r.Nat.RouterName); kv("UPnP", r.Nat.Upnp ? "ativo" : "sem resposta");
            var g = add("Servidores de jogos", "Tempo até o servidor mais próximo do serviço (login, loja, conteúdo). Não é o ping da partida.", new[] { "Serviço", "Servidor", "Função", "DNS", "Conexão", "Resultado" });
            foreach (var s in r.Services) foreach (var e in s.Endpoints) g.Rows.Add(new[] { s.Name, e.Host + ":" + e.Port, e.Role, Util.Ms(e.DnsMs), e.Ok ? Util.Ms(e.TcpMs) : "", e.Ok ? "conectou" : e.Error });
            var po = add("Portas abertas nesta máquina", "Portas em que algum programa aguarda conexão. O roteador normalmente bloqueia o acesso vindo da internet.", new[] { "Porta", "Programa", "Alcance", "Descrição" }); foreach (var x in r.Ports) po.Rows.Add(new[] { x.Port + "/" + x.Proto, x.Process, x.Address, x.Note });
            if (r.Errors.Count > 0) { var er = add("Testes que não terminaram", null, new[] { "Motivo" }); foreach (var x in r.Errors) er.Rows.Add(new[] { x }); }
            return l.Where(s => s.Rows.Count > 0 || s.Title == "Filtros do Wireshark").ToList();
        }

        public static List<string[]> MachineRows(Report r)
        {
            var m = r.Machine; var l = new List<string[]>(); Action<string, string> kv = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) l.Add(new[] { k, v }); };
            kv("Computador", m.Name); kv("Modelo", (m.Maker + " " + m.Model).Trim()); kv("Sistema", m.Os + " " + m.OsBuild + ", " + m.Arch); kv("Processador", m.Cpu + " (" + m.Cores + " núcleos, " + m.Threads + " threads)"); kv("Memória", m.RamGb.ToString("0.0") + " GB, " + m.RamUsedPct.ToString("0") + "% em uso"); kv("Pentes", string.Join(" + ", m.RamSticks)); kv("Vídeo", string.Join(", ", m.Gpus)); kv("Placa-mãe", m.Board); kv("BIOS", m.Bios);
            foreach (var d in m.Disks) kv("Disco " + d.Letter + ":", string.Format("{0} {1} {2}, {3:0} GB livres de {4:0} GB, saúde: {5}", d.Media, d.Bus, d.Model, d.FreeGb, d.TotalGb, d.Health.ToLower()));
            kv("Ligado há", m.Uptime); kv("Uso do processador", m.CpuPct.ToString("0") + "%"); kv("Mais memória", m.TopMemory); return l;
        }

        public static List<string[]> Metrics(Report r)
        {
            if (r.Source != null) { var c = r.Capture; return new List<string[]> { new[] { "Duração", c.Seconds < 120 ? c.Seconds.ToString("0") : (c.Seconds / 60).ToString("0"), c.Seconds < 120 ? "s" : "min" }, new[] { "Pacotes TCP", c.Tcp.ToString("N0"), "" }, new[] { "Dados reenviados", c.RetransPct.ToString("0.0"), "%" }, new[] { "Resposta do DNS", c.DnsCount == 0 ? "—" : (c.DnsAvg * 1000).ToString("0"), "ms" }, new[] { "Conexões que falharam", c.Failed.Sum(f => f.Count).ToString(), "" } }; }
            var net = r.Internet.Where(p => p.Answered).OrderBy(p => p.LossPct).ThenBy(p => p.Avg).FirstOrDefault(); var s = r.Speed; double load = Math.Max(s.DownPing != null && s.DownPing.Answered ? s.DownPing.Avg : 0, s.UpPing != null && s.UpPing.Answered ? s.UpPing.Avg : 0);
            return new List<string[]> { new[] { "Download", s.DownMbps > 0 ? s.DownMbps.ToString("0") : "—", "Mbps" }, new[] { "Upload", s.UpMbps > 0 ? s.UpMbps.ToString("0") : "—", "Mbps" }, new[] { "Resposta em repouso", net == null ? "—" : net.Avg.ToString("0"), "ms" }, new[] { "Resposta sob carga", load > 0 ? load.ToString("0") : "—", "ms" }, new[] { "Perda de pacotes", net == null ? "—" : net.LossPct.ToString("0.0"), "%" } };
        }
        public static readonly Tuple<Hop, string>[] Path = { Tuple.Create(Hop.Pc, "Computador"), Tuple.Create(Hop.Link, ""), Tuple.Create(Hop.Router, "Roteador"), Tuple.Create(Hop.Isp, "Provedor"), Tuple.Create(Hop.Remote, "Serviços e jogos") };
        public static string HopName(Report r, Hop h) { return h == Hop.Link ? (r.Link.IsWifi ? "Wi-Fi" : r.Link.Kind == "Cabo" ? "Cabo" : "Enlace") : Path.First(p => p.Item1 == h).Item2; }
        public static string HopText(Sev s) { return s == Sev.Crit ? "problema" : s == Sev.Warn ? "atenção" : s == Sev.Info ? "observação" : "normal"; }
        public static string SevText(Sev s) { return s == Sev.Crit ? "Grave" : s == Sev.Warn ? "Atenção" : s == Sev.Info ? "Para saber" : "Normal"; }
    }

    public static class ReportHtml
    {
        static string E(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        public static string DefaultFolder { get { string d = Path.Combine(Util.BaseDir, "Relatorios"); try { Directory.CreateDirectory(d); string t = Path.Combine(d, ".t"); File.WriteAllText(t, ""); File.Delete(t); return d; } catch { d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NetGrid"); Directory.CreateDirectory(d); return d; } } }
        public static string FileName(Report r) { string n = string.IsNullOrWhiteSpace(r.Client) ? r.Machine.Name ?? "computador" : r.Client; foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '-'); return n.Trim() + " " + r.Start.ToLocalTime().ToString("yyyy-MM-dd HH-mm") + ".html"; }

        public static void Save(Report r, string path)
        {
            var b = new StringBuilder(); string cl(Sev s) => s == Sev.Crit ? "crit" : s == Sev.Warn ? "warn" : s == Sev.Info ? "info" : "ok";
            b.Append("<!DOCTYPE html><html lang=pt-BR><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><title>" + (r.Source != null ? "Análise de captura " : "Diagnóstico de rede ") + E(r.Client ?? r.Machine.Name) + "</title><style>").Append(Css).Append("</style><main>");
            b.Append("<header><b class=mark>NETGRID</b><span>" + E(string.Join(" · ", new[] { r.Source != null ? "Captura: " + r.Source + ", computador " + r.Link.Ip : string.IsNullOrWhiteSpace(r.Client) ? null : "Cliente: " + r.Client, string.IsNullOrWhiteSpace(r.Technician) ? null : "Técnico: " + r.Technician, r.Start.ToLocalTime().ToString("dd/MM/yyyy HH:mm") }.Where(x => x != null))) + "</span></header>");
            b.Append("<h1 class=" + cl(r.Worst) + ">" + E(Diagnosis.Headline(r)) + "</h1><p class=lead>" + E(Diagnosis.Summary(r)) + "</p>" + (r.Source != null ? "" : "<div class=path>"));
            if (r.Source == null) foreach (var p in Technical.Path) { var s = Diagnosis.HopState(r, p.Item1); b.Append("<div class='hop " + cl(s) + "'><i></i><b>" + E(Technical.HopName(r, p.Item1)) + "</b><small>" + Technical.HopText(s) + "</small></div>"); }
            b.Append((r.Source != null ? "" : "</div>") + "<dl class=met>"); foreach (var m in Technical.Metrics(r)) b.Append("<div><dt>" + m[0] + "</dt><dd>" + m[1] + " <small>" + m[2] + "</small></dd></div>"); b.Append("</dl>");
            if (r.Findings.Count > 0) b.Append("<h2>O que foi encontrado</h2>");
            foreach (var f in r.Findings)
            {
                b.Append("<section class='card " + cl(f.Severity) + "'><span class=tag>" + Technical.SevText(f.Severity) + "</span><h3>" + E(f.Title) + "</h3><p>" + E(f.What) + "</p><p><b>O que isso causa:</b> " + E(f.Effect) + "</p><p><b>O que fazer:</b> " + E(f.Fix) + "</p>");
                b.Append("<details class=ev><summary>Evidências (confiança " + E(f.Confidence) + ")</summary><ul>" + string.Concat(f.Evidence.Select(x => "<li>" + E(x) + "</li>")) + "</ul></details></section>");
            }
            if (r.Source == null) { b.Append("<h2>Jogos online</h2><table><tr><th>Serviço<th>Situação<th>Resposta</tr>"); foreach (var s in r.Services) b.Append("<tr><td>" + E(s.Name) + "<td class=" + (s.Status == "Conectado" ? "ok" : s.Status == "Parcial" ? "info" : "warn") + ">" + E(s.Status) + "<td>" + (s.BestMs > 0 ? Util.Ms(s.BestMs) : "—")); b.Append("</table><p class=note>Ping estimado para partidas: " + E(string.Join(" · ", r.Regions.Select(x => x.Role + " " + (x.Ok ? Util.Ms(x.TcpMs) : "sem resposta")))) + "</p>");
            b.Append("<h2>Computador</h2><table>"); foreach (var k in Technical.MachineRows(r)) b.Append("<tr><th>" + E(k[0]) + "<td>" + E(k[1])); b.Append("</table>"); }
            b.Append("<details class=adv><summary>Avançado: detalhes técnicos</summary>"); foreach (var s in Technical.Sections(r)) { b.Append("<h4>" + E(s.Title) + "</h4>" + (s.Note == null ? "" : "<p class=note>" + E(s.Note) + "</p>")); if (s.Rows.Count == 0) continue; b.Append("<div class=scroll><table class=mono><tr>" + string.Concat(s.Head.Select(h => "<th>" + E(h))) + "</tr>"); foreach (var row in s.Rows) b.Append("<tr>" + string.Concat(row.Select(x => "<td>" + E(x)))); b.Append("</table></div>"); }
            b.Append("</details><footer>NetGrid " + r.Version + " · " + (r.Source != null ? "captura" : "teste") + " de " + r.DurationSec.ToString("0") + " s. Os resultados valem para " + (r.Source != null ? "o momento da captura" : "o momento do teste") + ".</footer></main></html>"); File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
        }
        internal const string Css = @":root{--v:#02070b;--p:#06131b;--l:#16455a;--c:#8debff;--t:#e3f6fb;--m:#8fb3c1;--a:#ffa63d;--r:#ff6a4d}*{box-sizing:border-box}body{margin:0;background:var(--v);color:var(--t);font:16px/1.55 'Segoe UI',system-ui,sans-serif}main{max-width:920px;margin:auto;padding:32px 24px 60px}header{display:flex;justify-content:space-between;gap:16px;flex-wrap:wrap;color:var(--m);border-bottom:1px solid var(--l);padding-bottom:12px}.mark{font:300 20px Bahnschrift,'Segoe UI';letter-spacing:.45em;color:var(--c)}h1{font:300 38px/1.15 Bahnschrift,'Segoe UI';margin:36px 0 8px}h2{font:400 21px Bahnschrift,'Segoe UI';margin:40px 0 12px;color:var(--c)}h3{font:600 19px 'Segoe UI';margin:2px 0 6px}h4{margin:26px 0 4px;color:var(--c)}.lead{font-size:18px;margin:0 0 28px}.ok{color:var(--c)}.info{color:#c4dbe4}.warn{color:var(--a)}.crit{color:var(--r)}.path{display:flex;margin:0 0 28px}.hop{flex:1;text-align:center;position:relative}.hop:before{content:'';position:absolute;left:-50%;right:50%;top:8px;height:2px;background:currentColor}.hop:first-child:before{display:none}.hop i{display:block;width:18px;height:18px;border:3px solid;border-radius:50%;margin:0 auto 6px;background:var(--v);position:relative;z-index:1}.hop b{display:block;color:var(--t);font-weight:500}.hop small{font-size:13px}.met{display:flex;flex-wrap:wrap;gap:8px 32px;margin:0;padding:16px 0;border:solid var(--l);border-width:1px 0}.met dt{color:var(--m);font-size:13px}.met dd{margin:0;font:300 30px Bahnschrift,'Segoe UI'}.met small{font-size:14px;color:var(--m)}.card{border-left:3px solid;background:var(--p);padding:14px 20px;margin:0 0 12px;break-inside:avoid}.card h3,.card p,.card li{color:var(--t)}.card p{margin:6px 0}.tag{font-size:13px}table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:7px 12px 7px 0;border-bottom:1px solid #0e2c3a;vertical-align:top}th{color:var(--m);font-weight:400}.mono{font:13px Consolas,monospace}.scroll{overflow-x:auto}.note{color:var(--m);font-size:14px}summary{cursor:pointer;color:var(--m)}.adv{margin-top:36px}.adv>summary{border:1px solid var(--c);color:var(--c);padding:10px 18px;display:inline-block}summary:focus-visible{outline:2px solid var(--t)}footer{margin-top:40px;color:var(--m);font-size:13px}@media(max-width:600px){.hop b{font-size:12px}h1{font-size:29px}}@media print{:root{--v:#fff;--p:#fff;--l:#aaa;--c:#00566e;--t:#111;--m:#555;--a:#a85a00;--r:#b52508}.info{color:#444}body{font-size:12px}main{padding:0;max-width:none}}";
    }
}
