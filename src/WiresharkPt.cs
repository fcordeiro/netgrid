using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NetGrid
{
    /// <summary>Configuração do Wireshark que acompanha o NetGrid: português, colunas simples, botões de filtro e cores com significado. Fica na pasta da sessão e não toca no Wireshark instalado pelo usuário.</summary>
    public static class WiresharkPt
    {
        /// <summary>Botões da barra: grupo//nome, filtro e explicação.</summary>
        public static readonly string[][] Buttons = {
            new[] { "Problemas//Dados reenviados", "tcp.analysis.retransmission", "Pacotes que se perderam e precisaram ser reenviados" },
            new[] { "Problemas//Fora de ordem ou faltando", "tcp.analysis.duplicate_ack || tcp.analysis.out_of_order || tcp.analysis.lost_segment", "Pacotes embaralhados ou que não chegaram" },
            new[] { "Problemas//Um lado não deu conta", "tcp.analysis.window_full || tcp.analysis.zero_window", "O computador ou o servidor não conseguiu receber mais" },
            new[] { "Problemas//Conexão recusada ou cortada", "tcp.flags.reset == 1", "Conexões recusadas ou encerradas à força" },
            new[] { "Problemas//Conexão que insistiu para abrir", "tcp.flags.syn == 1 && tcp.analysis.retransmission", "O destino demorou a responder, ou não respondeu" },
            new[] { "Problemas//Avisos da rede (ICMP)", "icmp.type in {3, 5, 11} || icmpv6.type in {1..4}", "Destino inacessível, pacote grande demais ou tempo esgotado" },
            new[] { "DNS//Todas as consultas", "dns", "Tradução de nomes de sites em endereços" },
            new[] { "DNS//Demorou mais de meio segundo", "dns.time > 0.5", "Respostas lentas de DNS" },
            new[] { "DNS//Terminou em erro", "dns.flags.rcode > 0", "Nome que não existe ou falha do servidor" },
            new[] { "Sites acessados", "tls.handshake.extensions_server_name || http.host", "Abertura de cada conexão com um site" },
            new[] { "Sem proteção", "http.request || ftp || telnet || pop || (imap && !tls) || (smtp && !tls)", "Tráfego que qualquer um no caminho consegue ler" },
            new[] { "Voz e jogos (UDP)", "udp && !dns && !mdns && !ssdp && !dhcp && !quic", "Chamadas, partidas e transmissões ao vivo" },
            new[] { "Rede local", "arp || dhcp || mdns || ssdp || llmnr || nbns", "Conversa entre os aparelhos da casa e o roteador" } };

        static readonly string[][] Colors = { // nome, filtro, letra, fundo; vale a primeira que combinar
            new[] { "Dados perdidos ou reenviados", "tcp.analysis.retransmission || tcp.analysis.lost_segment", "#ffffff", "#a8321a" },
            new[] { "Conexão recusada ou cortada", "tcp.flags.reset == 1", "#fff1c9", "#7a1f1f" },
            new[] { "Aviso da rede (destino inacessível, pacote grande)", "icmp.type in {3, 5, 11} || icmpv6.type in {1..4}", "#2a1200", "#ffb765" },
            new[] { "Um lado não deu conta de receber", "tcp.analysis.window_full || tcp.analysis.zero_window", "#2a1200", "#ffcf8f" },
            new[] { "Fora de ordem", "tcp.analysis.duplicate_ack || tcp.analysis.out_of_order", "#2a1200", "#ffe3b8" },
            new[] { "DNS com erro ou lento", "dns.flags.rcode > 0 || dns.time > 0.5", "#2a1200", "#ffd27a" },
            new[] { "DNS", "dns || mdns || llmnr", "#06222e", "#cfeaf5" },
            new[] { "Sem criptografia", "http || ftp || telnet || pop || (imap && !tls) || (smtp && !tls)", "#3a0f2c", "#f6d3ea" },
            new[] { "Abertura de conexão", "tcp.flags.syn == 1 || tcp.flags.fin == 1", "#06222e", "#b9d9e6" },
            new[] { "Conexão protegida (TLS ou QUIC)", "tls || quic", "#0a2a1c", "#dff3e6" },
            new[] { "Voz, vídeo e jogos (UDP)", "udp && !dhcp && !ssdp && !nbns", "#1d1440", "#e4def7" },
            new[] { "Endereços e descoberta na rede local", "arp || dhcp || ssdp || nbns || icmpv6 || icmp", "#33363a", "#e9ecee" },
            new[] { "Outros dados (TCP)", "tcp", "#1a2226", "#f4f8f9" } };

        static readonly string[][] Columns = {
            new[] { "Nº", "%m" }, new[] { "Hora", "%At" }, new[] { "Espera (s)", "%Gt" }, new[] { "Origem", "%s" }, new[] { "Destino", "%d" }, new[] { "Protocolo", "%p" }, new[] { "Tamanho", "%L" },
            new[] { "Site", "%Cus:tls.handshake.extensions_server_name or http.host or dns.qry.name:0:R" }, new[] { "O que aconteceu", "%i" } };

        static string Q(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
        /// <summary>Grava a configuração uma vez por sessão; o que a pessoa ajustar na janela depois é respeitado.</summary>
        public static void Prepare(string dir)
        {
            Directory.CreateDirectory(dir); if (File.Exists(Path.Combine(dir, "preferences"))) return; Action<string, string> put = (f, s) => File.WriteAllText(Path.Combine(dir, f), s, new UTF8Encoding(false));
            put("dfilter_buttons", string.Concat(Buttons.Select(b => "\"TRUE\"," + Q(b[0]) + "," + Q(b[1]) + "," + Q(b[2]) + "\n")));
            put("dfilters", string.Concat(Buttons.Select(b => Q(b[2]) + " " + b[1] + "\n")));
            put("coloring_rules.jsonc", "[\n" + string.Join(",\n", Colors.Select(c => "  { " + Q(c[0]) + ": { \"filter\": " + Q(c[1]) + ", \"foreground\": " + Q(c[2]) + ", \"background\": " + Q(c[3]) + ", \"enabled\": true } }")) + "\n]\n");
            put("preferences", "gui.column.format:\n" + string.Join(",\n", Columns.Select(c => "\t" + Q(c[0]) + ", " + Q(c[1]))) + "\ngui.update.enabled: FALSE\n"); put("language", "language: pt_BR\n");
        }
    }
}
