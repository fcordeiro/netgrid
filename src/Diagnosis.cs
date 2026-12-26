using System;
using System.Collections.Generic;
using System.Linq;

namespace NetGrid
{
    /// <summary>Transforma medições em conclusões. Todo limite usado está aqui, num só lugar.</summary>
    public static class Diagnosis
    {
        const int MinSegs = 400;          // abaixo disso a taxa de retransmissão não significa nada
        const double Bloat = 80;          // ms a mais sob carga; abaixo disso jogos e chamadas seguem utilizáveis
        static string F(double v, string f = "0.0") { return v.ToString(f); }

        public static void Build(Report r)
        {
            var o = r.Findings; o.Clear(); var l = r.Link;
            Action<Sev, Hop, string, string, string, string, string, string, string[]> add = (s, h, id, t, w, e, f, c, ev) => o.Add(new Finding { Severity = s, Where = h, Id = id, Title = t, What = w, Effect = e, Fix = f, Confidence = c, Evidence = ev.Where(x => x != null).ToList() });

            if (r.Source != null)
            {   // só há pacotes: nada se sabe do computador, do Wi-Fi nem do roteador de quem gravou
                Packets(r, add, new Ctx()); Traffic(r, add, 0); foreach (var f in o.Where(f => f.Id == "retransmissao" && f.Confidence == "baixa")) f.Fix = "Rode o diagnóstico no próprio computador, no momento da lentidão, para descobrir o trecho."; foreach (var f in o) f.What = f.What.Replace("durante o teste", "durante a captura"); Sort(o); return;
            }
            if (!l.Connected)
            {
                add(Sev.Crit, Hop.Link, "sem-link", "O computador está sem conexão", "Nenhuma placa de rede está conectada a um roteador.", "Nada que dependa de internet funciona.", "Conecte o cabo ou o Wi-Fi. Se não houver sinal, teste outro cabo e veja se a placa aparece no Gerenciador de Dispositivos.", "alta", new string[0]);
                Machine(r, add); Sort(o); return;
            }

            // ---- medidas-base ----
            var gw = r.Gateway; var ans = r.Internet.Where(p => p.Answered).OrderBy(p => p.LossPct).ThenBy(p => p.Avg).ToList(); var net = ans.FirstOrDefault();
            bool gwOk = gw != null && gw.Answered;
            // Roteador pode ignorar pings de propósito: só há perda local se ela também aparece além dele.
            double netLoss = net == null ? 100 : net.LossPct, localLoss = gwOk && net != null ? Math.Min(gw.LossPct, netLoss) : 0;
            bool localJit = gwOk && (gw.Jitter > 12 || gw.P95 > 40), localBad = localLoss >= 2 || localJit;
            double dbm = l.Rssi; bool weak = l.IsWifi && dbm != 0 && dbm <= -70;
            bool anyService = r.Services.Any(s => s.Status != "Sem conexão");
            double loadedAdd = r.Speed.Ok && net != null ? Math.Max(Delta(r.Speed.DownPing, net), Delta(r.Speed.UpPing, net)) : 0;
            double loadedLoss = Math.Max(Loss(r.Speed.DownPing), Loss(r.Speed.UpPing));
            // compara o roteador na mesma direção (download ou upload) que mais atrasou
            var gwLoaded = net != null && Delta(r.Speed.UpPing, net) > Delta(r.Speed.DownPing, net) ? r.Speed.GatewayLoadUp : r.Speed.GatewayLoad;
            double gwLoadAdd = gwOk ? Delta(gwLoaded, gw) : 0;

            // ---- internet ----
            if (net == null && !anyService && r.Services.Count > 0)
                add(Sev.Crit, gwOk ? Hop.Isp : Hop.Router, "sem-internet", "Há rede, mas não há internet", gwOk ? "O roteador responde, porém nada além dele responde." : "Nem o roteador nem a internet respondem.", "Sites, jogos e aplicativos não abrem.", gwOk ? "Reinicie o modem/roteador e confira os LEDs de sinal. Se continuar, acione o provedor." : "Reinicie o roteador e confira o cabo ou a senha do Wi-Fi.", "alta", new[] { "Gateway " + l.Gateway + (gwOk ? " respondeu" : " não respondeu") });

            // ---- enlace local ----
            if (l.IsWifi)
            {
                if (weak) add(dbm <= -80 ? Sev.Crit : Sev.Warn, Hop.Link, "wifi-fraco", "Sinal de Wi-Fi fraco", "O computador recebe pouco sinal do roteador (" + dbm + " dBm; o bom é acima de −65).", "A velocidade cai, os vídeos travam e os jogos dão picos de atraso.", "Aproxime o computador do roteador, retire obstáculos ou instale um ponto de acesso. Para jogos e chamadas, prefira o cabo.", "alta", new[] { "RSSI " + dbm + " dBm, qualidade " + l.SignalPct + "%", "Taxa negociada " + F(l.RxMbps, "0") + "/" + F(l.TxMbps, "0") + " Mbps" });
                if (l.Band == "2,4 GHz") add(Sev.Warn, Hop.Link, "wifi-24", "Conectado na faixa de 2,4 GHz", "O Wi-Fi está usando a faixa mais lenta e mais disputada.", "Velocidade limitada e interferência de vizinhos, micro-ondas e Bluetooth.", "Conecte na rede de 5 GHz do roteador, se houver. Ela alcança menos, mas é bem mais rápida.", "alta", new[] { "Canal " + l.Channel + ", " + l.Phy });
                if (l.Neighbors >= 5) add(Sev.Warn, Hop.Link, "wifi-canal", "Canal de Wi-Fi congestionado", l.Neighbors + " redes vizinhas disputam o mesmo canal.", "As redes esperam a vez para transmitir, o que causa lentidão em horários de pico.", l.Band == "2,4 GHz" ? "No roteador, escolha o canal 1, 6 ou 11 com menos redes, ou passe para 5 GHz." : "No roteador, troque o canal de 5 GHz ou deixe em automático e reinicie.", "média", new[] { "Canal " + l.Channel + " (" + l.Band + ")" });
            }
            if (l.Kind == "Cabo" && l.LinkMbps > 0 && l.LinkMbps <= 100)
                add(l.LinkMbps <= 10 ? Sev.Crit : Sev.Warn, Hop.Link, "cabo-100", "Cabo de rede limitado a " + F(l.LinkMbps, "0") + " Mbps", "A placa e o roteador negociaram uma velocidade baixa para cabo.", "Mesmo com plano mais rápido, este computador não passa de " + F(l.LinkMbps * 0.95, "0") + " Mbps.", "Troque o cabo por um Cat5e ou Cat6, teste outra porta do roteador e confira se elas são Gigabit. Um par rompido no cabo causa exatamente isso.", "média", new[] { "Link " + l.LinkMbps + " Mbps em " + l.Adapter });
            if (l.HalfDuplex) add(Sev.Warn, Hop.Link, "half-duplex", "Placa em modo half-duplex", "A placa não consegue enviar e receber ao mesmo tempo.", "Colisões, retransmissões e velocidade muito abaixo do plano.", "Volte a configuração de velocidade e duplex da placa para automático.", "alta", new string[0]);
            if (l.ErrorsDelta > 5) add(l.ErrorsDelta > 100 ? Sev.Crit : Sev.Warn, Hop.Link, "nic-erros", "A placa de rede registrou erros", l.ErrorsDelta + " pacotes chegaram corrompidos durante o teste.", "Cada pacote corrompido é descartado e enviado de novo.", l.Kind == "Cabo" ? "Troque o cabo e a porta do roteador. Se persistir, a placa de rede pode estar com defeito." : "Atualize o driver da placa. Se persistir, teste outro adaptador.", "alta", new[] { "Erros de entrada: " + l.ErrorsDelta, "Descartes: " + l.DiscardsDelta });
            if (localBad) add(localLoss >= 5 ? Sev.Crit : Sev.Warn, Hop.Link, "rede-local", "Instabilidade entre o computador e o roteador", "O problema já aparece dentro de casa, antes de chegar ao provedor.", "Travadas em jogos e chamadas, mesmo com a internet do provedor funcionando bem.", l.IsWifi ? "Faça o mesmo teste com cabo. Se melhorar, o problema é o Wi-Fi: posição do roteador, canal ou interferência." : "Troque o cabo e a porta do roteador. Se continuar, teste com outro computador para separar roteador de placa de rede.", l.IsWifi ? "média" : "alta", new[] { "Roteador: perda " + F(gw.LossPct) + "%, média " + Util.Ms(gw.Avg) + ", pior 5% " + Util.Ms(gw.P95) + ", oscilação " + Util.Ms(gw.Jitter) });

            // ---- provedor ----
            if (net != null && netLoss - localLoss >= 2) add(netLoss >= 5 ? Sev.Crit : Sev.Warn, Hop.Isp, "perda-provedor", "Perda de pacotes depois do roteador", F(netLoss) + "% dos pacotes se perderam a caminho da internet; até o roteador está normal.", "Quedas em jogos, voz picotada e páginas que demoram a abrir.", "Reinicie o modem. Se repetir em outro horário, envie este relatório ao provedor: a falha está na linha ou na rede dele.", gwOk ? "alta" : "média", r.Internet.Select(p => p.Label + ": " + p.Received + "/" + p.Sent + " respostas").ToArray());
            if (net != null && net.Avg > 80) add(net.Avg > 150 ? Sev.Crit : Sev.Warn, localJit ? Hop.Link : Hop.Isp, "latencia", "Tempo de resposta alto", "A internet demora " + Util.Ms(net.Avg) + " para responder, mesmo sem uso pesado.", "Atraso perceptível em jogos e chamadas.", l.Kind == "Móvel" ? "É comum em rede móvel. Para jogos, prefira internet fixa." : l.Vpn ? "Desligue a VPN e refaça o teste." : "Acione o provedor com este relatório; pode ser rota ruim ou linha saturada.", "média", new[] { "Média " + Util.Ms(net.Avg) + ", mínima " + Util.Ms(net.Min) });
            else if (net != null && net.Jitter > 15 && !localJit) add(Sev.Warn, Hop.Isp, "oscilacao", "Tempo de resposta instável", "O atraso varia muito de um pacote para o outro, e a variação surge depois do roteador.", "Jogos dão “teleporte” e chamadas ficam robóticas.", "Teste em outro horário. Se for sempre assim, acione o provedor.", "média", new[] { "Oscilação " + Util.Ms(net.Jitter) + ", pior 5% " + Util.Ms(net.P95) });
            if (loadedAdd > Bloat) add(loadedAdd > 250 ? Sev.Crit : Sev.Warn, gwLoadAdd > loadedAdd * 0.6 ? Hop.Link : Hop.Router, "congestionamento", "A conexão engasga quando está em uso", "Durante download ou upload, o tempo de resposta sobe " + Util.Ms(loadedAdd) + ".", "Basta alguém baixar algo ou enviar um vídeo para jogos e chamadas travarem.", "Ative QoS/SQM no roteador, limitando a cerca de 90% da velocidade do plano, ou evite downloads durante o jogo." + (gwLoadAdd > loadedAdd * 0.6 ? " Aqui o atraso já nasce " + (l.IsWifi ? "no Wi-Fi: " + (l.Band == "2,4 GHz" ? "use 5 GHz ou cabo." : "compare com um cabo de rede.") + "" : "na rede local.") : ""), "alta", new[] { "Em repouso " + Util.Ms(net.Avg), r.Speed.DownPing == null ? null : "Baixando " + Util.Ms(r.Speed.DownPing.Avg), r.Speed.UpPing == null ? null : "Enviando " + Util.Ms(r.Speed.UpPing.Avg), "Aumento até o roteador " + Util.Ms(Math.Max(0, gwLoadAdd)) });
            if (r.Speed.Ok && r.Speed.DownMbps < 10) add(Sev.Warn, localBad || weak ? Hop.Link : Hop.Isp, "velocidade", "Download abaixo de 10 Mbps", "Foram medidos " + F(r.Speed.DownMbps) + " Mbps.", "Vídeos em HD param para carregar e downloads demoram.", "Compare com o plano contratado. Teste com cabo e com outros aparelhos desligados antes de acionar o provedor.", "média", new[] { "Upload " + F(r.Speed.UpMbps) + " Mbps" });
            if (r.Mtu > 0 && r.Mtu < 1480) add(Sev.Warn, Hop.Router, "mtu", "Pacotes grandes não passam inteiros", "O caminho só aceita pacotes de até " + r.Mtu + " bytes; o normal é 1500, ou 1492 em PPPoE.", "Alguns sites e jogos ficam carregando sem abrir, enquanto outros funcionam.", l.Vpn ? "A VPN reduz esse valor. Teste sem ela." : "Ajuste o MTU da WAN no roteador para " + r.Mtu + ", ou ative “MSS clamping”.", "média", new[] { "MTU medido " + r.Mtu });

            // ---- DNS ----
            var cfg = r.Dns.Where(d => d.Configured).ToList(); var best = r.Dns.Where(d => !d.Configured && d.Ok > 0).OrderBy(d => d.Avg).FirstOrDefault(); var mine = cfg.FirstOrDefault();
            var dnsEv = r.Dns.Select(d => d.Label + " " + d.Server + ": média " + (d.Ok == 0 ? "sem resposta" : Util.Ms(d.Avg)) + ", falhas " + (d.Sent - d.Ok) + "/" + d.Sent).ToArray();
            string dnsFix = "Em Ferramentas, use “Definir DNS” para comparar e trocar o deste computador. Para valer em toda a casa, troque no roteador" + (best != null ? " (aqui o " + best.Label + " respondeu em " + Util.Ms(best.Avg) + ")." : ".");
            var c = r.Capture; bool capDnsSlow = c.Ran && c.DnsSlow >= 2 && c.DnsSlow * 20 >= c.DnsCount;
            if (mine != null && mine.Ok == 0 && best != null) add(Sev.Crit, Hop.Router, "dns-falha", "O servidor DNS configurado não responde", "O DNS é a “agenda” da internet, que transforma nomes de sites em endereços. O desta máquina não respondeu.", "Sites não abrem ou demoram vários segundos para começar.", dnsFix, "alta", dnsEv);
            else if (mine != null && mine.Ok > 0 && (mine.Avg > 150 || mine.Slow > 0 || mine.Sent - mine.Ok >= 2 || capDnsSlow)) add(mine.Avg > 500 || mine.Sent - mine.Ok >= 5 ? Sev.Crit : Sev.Warn, Hop.Router, "dns-lento", "DNS lento", "O DNS, que transforma nomes de sites em endereços, está demorando para responder.", "Cada site ou jogo espera antes de começar a carregar, mesmo com boa velocidade.", dnsFix, "alta", dnsEv.Concat(new[] { c.Ran ? "dns.time > 0.5: " + c.DnsSlow + " de " + c.DnsCount + " respostas" : null }).ToArray());
            else if (capDnsSlow) add(Sev.Warn, Hop.Router, "dns-lento", "Algumas consultas de DNS demoraram", c.DnsSlow + " consultas levaram mais de meio segundo.", "Alguns sites demoram a começar a abrir.", dnsFix, "média", dnsEv.Concat(c.SlowDnsList.Take(5).Select(s => s.Name + ": " + F(s.Seconds, "0.00") + " s")).ToArray());

            Packets(r, add, new Ctx { LocalBad = localBad, Weak = weak, LocalLoss = localLoss, NetLoss = netLoss, LoadedAdd = loadedAdd, LoadedLoss = loadedLoss, GwLoadAdd = gwLoadAdd });
            if (net != null || anyService) Traffic(r, add, net == null ? 0 : net.Avg);

            // ---- jogos ----
            var down = r.Services.Where(s => s.Status == "Sem conexão").ToList(); var part = r.Services.Where(s => s.Status == "Parcial").ToList();
            if (down.Count > 0 && anyService) add(Sev.Warn, Hop.Remote, "jogos-fora", "Sem acesso a: " + string.Join(", ", down.Select(s => s.Name)), "Os servidores desses serviços não responderam, mas o resto da internet funciona.", "Não será possível entrar ou jogar online nesses serviços.", "Veja a página de status do serviço. Se ele estiver no ar, revise firewall, antivírus, controle dos pais e bloqueios no roteador.", "média", down.SelectMany(s => s.Endpoints).Select(e => e.Host + ":" + e.Port + " " + e.Error).ToArray());
            if (part.Count > 0) add(Sev.Info, Hop.Remote, "jogos-parcial", "Acesso parcial a: " + string.Join(", ", part.Select(s => s.Name)), "Uma parte dos servidores respondeu e outra não.", "Login, loja ou partidas podem falhar em alguns momentos.", "Repita o teste em alguns minutos. Se o mesmo servidor falhar sempre, pode haver bloqueio de porta.", "baixa", part.SelectMany(s => s.Endpoints).Where(e => !e.Ok).Select(e => e.Host + ":" + e.Port + " " + e.Error).ToArray());

            // ---- NAT ----
            var n = r.Nat;
            if (r.Services.Count > 0 && !n.UdpOk && anyService) add(Sev.Warn, Hop.Router, "udp", "Jogos e voz podem estar bloqueados (UDP)", "Nenhum servidor de teste respondeu por UDP, o tipo de tráfego usado em partidas e voz.", "O jogo entra no menu, mas não encontra partida, ou a voz não funciona.", "Revise o firewall do roteador e o antivírus. Em rede corporativa ou pública, isso costuma ser bloqueado de propósito.", "média", new[] { "STUN sem resposta" });
            if (n.Symmetric) add(Sev.Warn, Hop.Router, "nat", "NAT restrito", "O roteador (ou o provedor) troca a porta a cada destino, o que dificulta a conexão direta entre jogadores.", "Dificuldade para achar partidas, ouvir amigos ou ser anfitrião. No console aparece como NAT estrito ou tipo 3.", n.Cgnat ? "Peça ao provedor um IP público ou IPv6, porque o compartilhamento de IP está na rede dele." : "Ative o UPnP no roteador ou libere as portas do jogo para este aparelho.", "alta", new[] { "Portas vistas de fora: " + n.Mapping });
            if (n.Cgnat) add(Sev.Info, Hop.Isp, "cgnat", "O provedor compartilha seu IP com outros clientes (CGNAT)", "O roteador não recebe um endereço público só dele.", "Navegar funciona normalmente, mas hospedar partidas, acessar câmeras e abrir portas não funciona.", "Se precisar disso, peça um IP público ao provedor ou use IPv6.", n.RouterWanIp != null ? "alta" : "média", new[] { "IP visto de fora " + n.PublicIp, n.RouterWanIp == null ? null : "IP do roteador " + n.RouterWanIp });
            if (n.DoubleNat) add(Sev.Warn, Hop.Router, "nat-duplo", "Dois roteadores em sequência (NAT duplo)", "O roteador está ligado atrás de outro que também faz NAT.", "NAT restrito nos consoles e abertura de portas que não funciona.", "Coloque o modem do provedor em modo bridge, ou o segundo roteador em modo ponto de acesso.", n.RouterWanIp != null ? "alta" : "média", new[] { n.RouterWanIp == null ? null : "IP WAN do roteador " + n.RouterWanIp, n.SecondRouter == null ? null : "Segundo roteador na rota: " + r.Link.Gateway + " → " + n.SecondRouter });

            // ---- configuração ----
            if (l.Vpn) add(Sev.Info, Hop.Pc, "vpn", "Há uma VPN ativa", "O tráfego passa por " + l.VpnName + ".", "Aumenta o tempo de resposta e pode reduzir a velocidade. Os resultados incluem esse efeito.", "Desligue a VPN e repita o teste para comparar.", "alta", new string[0]);
            if (!string.IsNullOrEmpty(l.Proxy)) add(Sev.Warn, Hop.Pc, "proxy", "Há um proxy configurado no Windows", "Navegadores enviam o tráfego por " + l.Proxy + ".", "Pode deixar tudo lento ou impedir a navegação, e às vezes é sinal de programa indesejado.", "Se o cliente não reconhece esse proxy, desative em Configurações > Rede e Internet > Proxy e rode o antivírus.", "alta", new string[0]);
            if (l.AutoTuning != null && l.AutoTuning != "normal" && l.AutoTuning != "experimental") add(Sev.Warn, Hop.Pc, "autotuning", "O Windows está limitando a recepção de dados", "O ajuste automático da janela TCP está em “" + l.AutoTuning + "”.", "Downloads não atingem a velocidade do plano, principalmente de servidores distantes.", "Em Ferramentas, use “Restaurar ajuste automático do TCP”.", "alta", new[] { "autotuninglevel=" + l.AutoTuning });
            if (l.WifiDetailsBlocked) add(Sev.Info, Hop.Pc, "wifi-local", "Alguns dados do Wi-Fi foram ocultados pelo Windows", "O Windows 11 só mostra nome da rede, canal e vizinhos quando a localização está ligada.", "O diagnóstico de sinal e canal fica menos preciso.", "Ative Configurações > Privacidade > Localização, inclusive para aplicativos da área de trabalho, e repita.", "alta", new string[0]);
            var risky = r.Ports.Where(p => p.Risky).ToList();
            if (risky.Count > 0) add(Sev.Info, Hop.Pc, "portas", "Serviços de acesso abertos na rede local", string.Join("; ", risky.Select(p => "porta " + p.Port + " (" + p.Process + ")")) + ".", "Outros aparelhos da rede podem tentar se conectar a este computador.", "Se o cliente não usa esses recursos, desative-os.", "alta", risky.Select(p => p.Port + "/TCP " + p.Process + ": " + p.Note).ToArray());

            Machine(r, add); Sort(o);
        }

        class Ctx { public bool LocalBad, Weak; public double LocalLoss, NetLoss, LoadedAdd, LoadedLoss, GwLoadAdd; }
        static double Delta(PingStats a, PingStats b) { return a != null && a.Answered ? a.Avg - b.Avg : 0; }
        static double Loss(PingStats a) { return a == null || a.Sent < 10 ? 0 : a.LossPct; }
        static void Sort(List<Finding> o) { var s = o.OrderByDescending(f => f.Severity).ToList(); o.Clear(); o.AddRange(s); }

        static void Packets(Report r, Action<Sev, Hop, string, string, string, string, string, string, string[]> add, Ctx x)
        {
            var c = r.Capture; var l = r.Link; if (!c.Ran) return;
            if (c.Segs >= MinSegs)
            {
                double pct = c.RetransPct, idle = c.SegsIdle >= 200 ? c.IdlePct : 0; bool significant = c.Retrans >= 10 && (pct >= 1 || idle >= 1.5);
                if (significant)
                {
                    var top = c.Peers.FirstOrDefault(); double share = top == null || c.Retrans == 0 ? 0 : (double)top.Retrans / c.Retrans; int others = c.Peers.Count(p => p.Segments > 100 && p != top);
                    string cause, fix, conf; Hop where; bool loadOnly = c.RetransLoad > c.Retrans * 0.8 && idle < 0.7;
                    if (l.ErrorsDelta > 5 || l.HalfDuplex) { cause = "Causa provável: hardware. A própria placa registrou pacotes corrompidos"; where = Hop.Link; conf = "alta"; fix = "Troque o cabo, teste outra porta do roteador e atualize o driver da placa."; }
                    else if (l.IsWifi && (x.Weak || x.LocalBad)) { cause = "Causa provável: Wi-Fi ruim. A falha já aparece entre o computador e o roteador"; where = Hop.Link; conf = x.Weak && x.LocalBad ? "alta" : "média"; fix = "Teste com cabo para confirmar. Depois melhore o sinal: " + (l.Band == "2,4 GHz" ? "rede de 5 GHz, " : "") + "outro canal ou roteador mais perto."; }
                    else if (l.Kind == "Cabo" && x.LocalBad) { cause = "Causa provável: hardware local (cabo, porta do roteador ou placa)"; where = Hop.Link; conf = "média"; fix = "Troque o cabo e a porta do roteador, nessa ordem."; }
                    else if (loadOnly || x.LoadedAdd > Bloat) { cause = "Causa provável: congestionamento. As perdas aparecem quando a conexão está cheia"; where = Hop.Router; conf = x.LoadedAdd > Bloat ? "alta" : "média"; fix = "Ative QoS/SQM no roteador e descubra quem consome a banda na casa."; }
                    else if (share > 0.7 && others >= 3) { cause = "Causa provável: um servidor específico (" + top.Host + "). Os demais estão normais"; where = Hop.Remote; conf = "média"; fix = "Não há o que corrigir no cliente. Repita mais tarde ou contate esse serviço."; }
                    else if (x.NetLoss - x.LocalLoss >= 2) { cause = "Causa provável: rede do provedor. Até o roteador não há perda"; where = Hop.Isp; conf = "alta"; fix = "Reinicie o modem e, se repetir, envie este relatório ao provedor."; }
                    else { cause = "A causa não ficou clara nas medições"; where = Hop.Isp; conf = "baixa"; fix = "Repita o teste no momento da lentidão e, se possível, com cabo, para comparar."; }
                    // Sob saturação, o TCP perde pacotes de propósito para achar o limite da linha.
                    Sev s = loadOnly && pct < 3 ? Sev.Info : Math.Max(pct, idle) >= 4 ? Sev.Crit : Sev.Warn;
                    if (c.Incomplete) conf = "baixa";
                    add(s, where, "retransmissao", s == Sev.Info ? "Retransmissões apenas com a rede no limite" : "Muitos pacotes precisam ser reenviados", F(pct) + "% dos dados foram enviados mais de uma vez. " + cause + ".", s == Sev.Info ? "Em parte é normal: é assim que a conexão descobre a velocidade máxima." : "Tudo fica mais lento do que o plano permite, com travadas em vídeos, jogos e downloads.", fix, conf,
                        new[] { "tcp.analysis.retransmission: " + c.Retrans + " de " + c.Segs + " segmentos (recebidos " + c.RetransIn + ", enviados " + c.RetransOut + ")", "Fora do teste de velocidade " + F(c.IdlePct, "0.00") + "%, durante " + F(c.LoadPct, "0.00") + "%", c.Incomplete ? "Captura incompleta: a taxa real pode ser diferente" : null }
                        .Concat(c.Peers.Where(p => p.Retrans > 0).Take(4).Select(p => p.Host + (p.Process != "" ? " [" + p.Process + "]" : "") + ": " + p.Retrans + " reenvios (" + F(p.RetransPct) + "%)")).ToArray());
                }
                // window_full marcado em pacote recebido = o remoto encheu a NOSSA janela.
                bool ours = c.WindowFullByRemote >= 20 || c.ZeroWindowOurs >= 5;
                if (ours)
                {
                    bool pc = r.Machine.CpuPct > 80 || r.Machine.RamUsedPct > 88 || c.ZeroWindowOurs >= 5, tuning = l.AutoTuning != null && l.AutoTuning != "normal" && l.AutoTuning != "experimental";
                    add(pc || tuning ? Sev.Warn : Sev.Info, Hop.Pc, "janela", "O computador não acompanha o que a rede entrega", "A rede enviou dados mais rápido do que os programas deste computador conseguiram receber.", "O download é freado pelo próprio computador, não pela internet.", tuning ? "Use “Restaurar ajuste automático do TCP” em Ferramentas." : "Feche programas pesados, verifique antivírus e disco, e repita o teste.", pc || tuning ? "alta" : "baixa", new[] { "tcp.analysis.window_full (entrada): " + c.WindowFullByRemote, "Janela zerada por este computador: " + c.ZeroWindowOurs, "CPU " + F(r.Machine.CpuPct, "0") + "%, memória " + F(r.Machine.RamUsedPct, "0") + "%" });
                }
                else if (c.WindowFullByUs >= 50 || c.ZeroWindowRemote >= 10) add(Sev.Info, Hop.Remote, "janela-remota", "O servidor do outro lado limitou o envio", "Este computador enviou dados mais rápido do que o destino aceitou.", "O upload para esse destino fica abaixo do possível. Não é problema da rede do cliente.", "Nenhuma ação necessária neste computador.", "média", new[] { "tcp.analysis.window_full (saída): " + c.WindowFullByUs });
                double ooo = 100.0 * c.OutOfOrder / c.Segs;
                if (ooo >= 1 && c.OutOfOrder >= 20) add(ooo >= 5 && !c.Incomplete ? Sev.Warn : Sev.Info, l.IsWifi && x.LocalBad ? Hop.Link : Hop.Isp, "fora-de-ordem", "Pacotes chegando fora de ordem", F(ooo) + "% dos pacotes chegaram embaralhados.", "O computador precisa esperar e reorganizar, o que derruba a velocidade e atrapalha jogos.", l.IsWifi ? "Teste com cabo. Se sumir, é interferência no Wi-Fi; se continuar, é a rota do provedor." : "Costuma ser balanceamento de rotas no provedor. Envie este relatório a ele.", c.Incomplete ? "baixa" : "média", new[] { "tcp.analysis.out_of_order: " + c.OutOfOrder, "tcp.analysis.duplicate_ack: " + (c.DupAckIn + c.DupAckOut) });
            }
        }

        /// <summary>Conclusões que vêm dos pacotes, mas não dependem de volume: valem para o diagnóstico e para o gravador de falhas.</summary>
        public static void Traffic(Report r, Action<Sev, Hop, string, string, string, string, string, string, string[]> add, double ping)
        {
            var c = r.Capture; if (!c.Ran) return; Func<string, string> prog = s => string.IsNullOrEmpty(s) ? "programa não identificado" : s;
            foreach (var x in c.Conflicts.Take(3))
                add(x.Own || x.Router ? Sev.Crit : Sev.Warn, x.Own ? Hop.Pc : Hop.Router, "conflito-ip", x.Own ? "Outro aparelho usa o mesmo IP deste computador" : x.Router ? "Dois aparelhos respondem pelo endereço do roteador" : "Dois aparelhos disputam o mesmo IP", "O endereço " + x.Ip + " aparece em mais de um aparelho ao mesmo tempo.", x.Own ? "A conexão cai e volta sem motivo aparente." : x.Router ? "A internet some e volta para a casa toda." : "Os dois aparelhos perdem a conexão de tempos em tempos.",
                    x.Own ? "Use “Renovar endereço IP” em Ferramentas. Se este computador tem IP fixo, troque por um fora da faixa automática do roteador." : x.Router ? "Procure outro roteador, repetidor ou câmera com o IP " + x.Ip + " e mude o endereço dele. Se não houver nenhum, alguém pode estar interceptando a rede: troque a senha do Wi-Fi." : "Reinicie os dois aparelhos. Se um deles tem IP fixo, deixe em automático.", x.Own ? "alta" : "média", new[] { x.Ip + " anunciado por " + string.Join(" e ", x.Macs), "Repetidores de Wi-Fi antigos podem causar essa leitura" });
            if (c.DhcpServers.Count > 1) add(Sev.Warn, Hop.Router, "dhcp-duplo", "Mais de um equipamento distribui endereços na rede", "Responderam ao pedido de endereço: " + string.Join(" e ", c.DhcpServers) + ".", "Conforme quem responde primeiro, o aparelho fica sem internet ou não enxerga os outros.", "Deixe só o roteador principal com o DHCP ligado. No outro, use o modo ponto de acesso ou desligue o DHCP. Em empresas, dois servidores podem ser intencionais.", "média", c.DhcpServers.Select(s => "Servidor DHCP " + s).ToArray());

            long badDns = c.DnsServFail + c.DnsRefused + c.DnsNoAnswer, all = c.DnsCount + c.DnsNoAnswer;
            if (badDns >= 5 && badDns * 10 >= all && !r.Findings.Any(f => f.Id == "dns-falha")) add(badDns * 3 >= all ? Sev.Crit : Sev.Warn, Hop.Router, "dns-erros", "O DNS está falhando em parte das consultas", badDns + " de " + all + " consultas terminaram em erro ou sem resposta.", "Alguns sites não abrem na primeira tentativa ou parecem fora do ar.", "Em Ferramentas, use “Definir DNS” para comparar e trocar. Se só um endereço falhar, o problema é daquele site.", "média", new[] { "Sem resposta " + c.DnsNoAnswer + ", falha do servidor " + c.DnsServFail + ", recusadas " + c.DnsRefused }.Concat(c.DnsErrors.Where(e => e.Kind != "o nome não existe").Take(5).Select(e => e.Name + ": " + e.Kind + " (" + e.Server + ")")).ToArray());

            bool noV6 = c.V6Dead >= 3 && c.V6Ok == 0;
            if (noV6) add(Sev.Warn, Hop.Router, "ipv6-mudo", "O IPv6 está ligado, mas não funciona", "Os programas tentaram " + c.V6Dead + " conexões por IPv6 e nenhuma teve resposta.", "Sites e jogos demoram a abrir, porque só passam para o IPv4 depois de esperar.", "Reinicie o roteador. Se continuar, peça ao provedor para corrigir o IPv6 ou desligue-o no roteador.", "média", new[] { "Conexões IPv6: " + c.V6Connects + " tentadas, " + c.V6Ok + " abertas" });
            var fail = c.Failed.Where(f => !(noV6 && f.Ip.Contains(":"))).ToList(); int tries = fail.Sum(f => f.Count), far = fail.Where(f => !f.Refused && !f.Lan).Select(f => f.Ip).Distinct().Count(); bool wide = far >= 5 && tries * 5 >= c.Connects;
            if (fail.Any(f => f.Count >= 2) || wide)
            {
                var one = fail.Select(f => f.Process).Distinct().ToList(); string who = one.Count == 1 && one[0] != "" ? one[0] : null;
                add(wide ? Sev.Warn : Sev.Info, wide ? Hop.Isp : Hop.Remote, "conexoes-falhas", who != null ? who + " não consegue se conectar" : wide ? "Muitas conexões ficam sem resposta" : "Alguns programas não conseguem se conectar", tries + (tries == 1 ? " tentativa de conexão falhou" : " tentativas de conexão falharam") + " durante o teste, de " + c.Connects + ".", "O programa espera, tenta de novo ou mostra erro, mesmo com a internet funcionando.",
                    fail.All(f => f.Lan) ? "O destino é um aparelho da própria rede: confira se ele está ligado e se o IP mudou." : "“Sem resposta” costuma ser bloqueio no firewall, no antivírus ou no roteador, ou servidor fora do ar. “Recusada” quer dizer que o servidor respondeu, mas não aceita a conexão.", "média", fail.Take(6).Select(f => prog(f.Process) + " → " + f.Host + ":" + f.Port + " " + (f.Refused ? "recusada" : "sem resposta") + (f.Lan ? ", aparelho da rede local" : "") + " (" + f.Count + "×)").ToArray());
            }

            // Mediana de 3 ou mais conexões, fora do teste de velocidade: uma demora isolada não acusa ninguém.
            var slow = c.Servers.Where(s => s.Conns >= 3 && !Tshark.Lan(s.Ip) && (s.ConnectMs > Math.Max(400, ping + 300) || s.ReplyMs > 800)).ToList(); int seen = c.Servers.Count(s => s.Conns >= 3);
            if (slow.Count > 0 && (slow.Count <= 2 || slow.Count * 2 < seen)) add(Sev.Info, Hop.Remote, "servidor-lento", slow.Count == 1 ? "Um servidor demora a responder: " + slow[0].Host : slow.Count + " servidores demoram a responder", "O restante da internet respondeu normalmente no mesmo momento.", "A lentidão aparece só no site ou programa que usa esse servidor.", "Não há o que corrigir neste computador. Repita mais tarde ou contate o serviço.", "média", slow.Take(5).Select(s => s.Host + (s.Process == "" ? "" : " [" + s.Process + "]") + ": conectou em " + Util.Ms(s.ConnectMs) + (s.ReplyMs < 0 ? "" : ", respondeu em mais " + Util.Ms(s.ReplyMs)) + " (" + s.Conns + " conexões)").ToArray());
            if (c.TooBig >= 3 && !r.Findings.Any(f => f.Id == "mtu")) add(Sev.Info, Hop.Router, "mtu-aviso", "Pacotes grandes são recusados no caminho", "Um equipamento avisou " + c.TooBig + " vezes que o pacote não cabia.", "Costuma se resolver sozinho. Se algum site ou VPN conecta e trava, esta é a pista.", "Se houver sintomas, ajuste o MTU do roteador" + (c.TooBigMtu > 0 ? " para " + c.TooBigMtu : "") + " ou teste sem a VPN.", "baixa", new[] { "ICMP “fragmentation needed”: " + c.TooBig + (c.TooBigMtu > 0 ? ", MTU informado " + c.TooBigMtu : "") });
        }

        static void Machine(Report r, Action<Sev, Hop, string, string, string, string, string, string, string[]> add)
        {
            var m = r.Machine;
            if (m.RamUsedPct >= 85) add(m.RamUsedPct >= 93 ? Sev.Crit : Sev.Warn, Hop.Pc, "memoria", "Memória quase cheia", F(m.RamUsedPct, "0") + "% dos " + F(m.RamGb, "0") + " GB estão em uso.", "O Windows passa a usar o disco como memória e tudo fica lento, inclusive a navegação.", "Feche os programas que mais consomem e revise o que inicia com o Windows." + (m.RamGb < 7.5 ? " Com menos de 8 GB, vale ampliar a memória." : ""), "alta", new[] { "Maiores consumidores: " + m.TopMemory });
            if (m.CpuPct >= 85) add(Sev.Warn, Hop.Pc, "cpu", "Processador sobrecarregado", "O processador estava em " + F(m.CpuPct, "0") + "% antes dos testes.", "Programas respondem devagar e a rede parece lenta sem ser.", "Abra o Gerenciador de Tarefas e encerre o que estiver consumindo. Se for desconhecido, rode o antivírus.", "média", new string[0]);
            foreach (var d in m.Disks)
            {
                if (d.Health == "Com falha" || d.Health == "Em alerta") add(Sev.Crit, Hop.Pc, "disco-saude", "O disco " + d.Letter + ": está " + d.Health.ToLower(), "O próprio disco (" + d.Model + ") informa problema.", "Risco de perder arquivos e lentidão geral.", "Faça backup hoje e troque o disco. Não rode desfragmentação nele.", "alta", new[] { d.Model + " · " + d.Media });
                double free = d.TotalGb > 0 ? 100 * d.FreeGb / d.TotalGb : 100;
                if (d.System && (free < 10 || d.FreeGb < 10)) add(d.FreeGb < 4 ? Sev.Crit : Sev.Warn, Hop.Pc, "disco-cheio", "Pouco espaço no disco " + d.Letter + ":", "Restam " + F(d.FreeGb) + " GB (" + F(free, "0") + "%).", "O Windows perde desempenho e as atualizações falham.", "Use “Limpeza de disco” em Manutenção.", "alta", new string[0]);
                if (d.System && d.Media == "HD mecânico") add(Sev.Info, Hop.Pc, "hd", "O Windows roda em um HD mecânico", "HDs são muito mais lentos que SSDs.", "Demora para ligar, abrir programas e navegar, mesmo com internet boa.", "Trocar por um SSD é a melhoria que o cliente mais vai notar.", "alta", new[] { d.Model });
            }
            if (m.UptimeDays > 14) add(Sev.Info, Hop.Pc, "reinicio", "Há " + (int)m.UptimeDays + " dias sem reiniciar", "Fechar a tampa ou usar “Desligar” com inicialização rápida não reinicia o Windows de verdade.", "Acúmulo de programas presos e atualizações pendentes.", "Reinicie o computador pelo menu Iniciar > Reiniciar.", "alta", new string[0]);
        }

        public static string Headline(Report r)
        {
            int c = r.Findings.Count(f => f.Severity == Sev.Crit), w = r.Findings.Count(f => f.Severity == Sev.Warn);
            if (c + w == 0) return "Nenhum problema encontrado";
            return c > 0 ? (c == 1 ? "1 problema grave encontrado" : c + " problemas graves encontrados") + (w > 0 ? (w == 1 ? " e 1 ponto de atenção" : " e " + w + " pontos de atenção") : "") : w == 1 ? "1 ponto de atenção encontrado" : w + " pontos de atenção encontrados";
        }

        /// <summary>Em uma frase, onde está o gargalo.</summary>
        public static string Summary(Report r)
        {
            var bad = r.Findings.Where(f => f.Severity >= Sev.Warn).ToList(); string cap = r.Capture.Ran ? "" : " A análise de pacotes não foi feita, então falhas intermitentes podem ter passado.";
            if (r.Capture.Incomplete) cap = " A captura de pacotes ficou incompleta; repita o teste para confirmar."; if (r.Source != null) return (bad.Count == 0 ? r.Capture.Segs < MinSegs ? "Não há sinal de problema, mas a captura tem pouco tráfego para uma conclusão." : "O tráfego gravado não mostra problemas de rede." : "Conclusões tiradas só dos pacotes gravados.") + (r.Capture.TimedOut ? " A análise passou do tempo limite e ficou parcial." : ""); if (bad.Count == 0) return "No momento do teste, a conexão e o computador estavam funcionando bem." + cap;
            var h = bad.GroupBy(f => f.Where).OrderByDescending(g => g.Sum(f => f.Severity == Sev.Crit ? 3 : 1)).First().Key;
            string s = h == Hop.Pc ? "O que mais pesa está no próprio computador, não na internet." : h == Hop.Link ? "O que mais pesa está entre o computador e o roteador (" + (r.Link.IsWifi ? "Wi-Fi" : "cabo ou placa") + ")." : h == Hop.Router ? "O que mais pesa está no roteador ou na configuração da rede." : h == Hop.Isp ? "O que mais pesa está depois do roteador, na rede do provedor." : "O que mais pesa está nos servidores acessados, fora da rede do cliente.";
            return s + cap;
        }

        public static Sev HopState(Report r, Hop h) { var l = r.Findings.Where(f => f.Where == h).Select(f => f.Severity).ToList(); return l.Count == 0 ? Sev.Ok : l.Max(); }
    }
}
