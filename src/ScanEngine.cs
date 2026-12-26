using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    public enum StageState { Waiting, Running, Done, Skipped }

    public class ScanEngine
    {
        public static readonly string[] Stages = { "Computador", "Conexão local", "Internet", "DNS", "Velocidade", "Jogos", "Portas e NAT", "Pacotes" };
        public Action<int, StageState, string> OnStage = (i, s, m) => { };
        public Action<int> OnPing = v => { };

        public Report Run(string client, string tech, CancellationToken ct)
        {
            var r = new Report { Start = DateTime.UtcNow, Client = client, Technician = tech }; var sw = Stopwatch.StartNew(); Capture cap = null; var load = new List<Tuple<double, double>>();
            Action<int, string, Func<string>> stage = (i, msg, f) =>
            {
                ct.ThrowIfCancellationRequested(); OnStage(i, StageState.Running, msg);
                try { OnStage(i, StageState.Done, f()); }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { var x = e is AggregateException ? e.GetBaseException() : e; if (x is OperationCanceledException) throw x; r.Errors.Add(Stages[i] + ": " + x.Message); OnStage(i, StageState.Skipped, "Não foi possível medir: " + x.Message); }
            };
            try
            {
                stage(0, "Lendo hardware e sistema", () => { r.Machine = SystemInfo.Collect(); return r.Machine.Os + " · " + r.Machine.Cpu; });
                IPv4InterfaceStatistics s0 = null; NetworkInterface nic = null;
                stage(1, "Identificando a placa e o tipo de conexão", () => { r.Link = NetInfo.Collect(); nic = NetInfo.Find(r.Link); if (nic != null) s0 = nic.GetIPv4Statistics(); return NetInfo.TipoLongo(r.Link) + (r.Link.IsWifi && r.Link.Rssi != 0 ? " · sinal " + r.Link.Rssi + " dBm" : r.Link.LinkMbps > 0 ? " · " + r.Link.LinkMbps.ToString("0") + " Mbps" : ""); });
                if (!r.Link.Connected) { for (int i = 2; i < 8; i++) OnStage(i, StageState.Skipped, "Sem conexão"); return End(r, sw); }

                r.Capture.Reason = Capture.Unavailable();
                if (r.Capture.Reason == null) { OnStage(7, StageState.Running, "Iniciando captura"); cap = new Capture(); if (!cap.Start(r.Link.IfIndex)) { r.Capture.Reason = "O Windows recusou a captura: " + cap.Error; cap = null; } else OnStage(7, StageState.Running, "Capturando durante os testes"); }

                stage(2, "Medindo perda e tempo de resposta", () =>
                {
                    var l = r.Link; var g = l.Gateway == null ? null : Task.Run(() => NetTests.PingMany(l.Gateway, "Roteador", 60, 100, ct));
                    var a = Task.Run(() => NetTests.PingMany("1.1.1.1", "Cloudflare", 60, 100, ct, null, OnPing)); var b = Task.Run(() => NetTests.PingMany("8.8.8.8", "Google", 60, 100, ct));
                    r.Gateway = g == null ? null : g.Result; r.Internet.Add(a.Result); r.Internet.Add(b.Result);
                    if (cap != null) NetTests.DhcpProbe(l); OnStage(2, StageState.Running, "Traçando a rota"); r.Route = NetTests.Trace("1.1.1.1", ct); r.Mtu = NetTests.Mtu("1.1.1.1"); string er; r.Ipv6Ok = l.Ipv6.Count > 0 && NetTests.TcpMs(IPAddress.Parse("2606:4700:4700::1111"), 443, 2000, out er) >= 0;
                    var ok = r.Internet.Where(p => p.Answered).ToList(); return ok.Count == 0 ? "A internet não respondeu aos pings" : Util.Ms(ok.Min(p => p.Avg)) + " · perda " + ok.Min(p => p.LossPct).ToString("0.0") + "%";
                });
                stage(3, "Consultando servidores DNS", () =>
                {
                    var list = r.Link.Dns.Take(3).Select(d => Tuple.Create(d, "Configurado", true)).ToList(); foreach (var p in new[] { Tuple.Create("1.1.1.1", "Cloudflare", false), Tuple.Create("8.8.8.8", "Google", false) }) if (!r.Link.Dns.Contains(p.Item1)) list.Add(p);
                    var ts = list.Select(d => Task.Run(() => NetTests.Dns(d.Item1, d.Item2, d.Item3, ct))).ToArray(); Task.WaitAll(ts); r.Dns = ts.Select(t => t.Result).ToList();
                    var m = r.Dns.FirstOrDefault(d => d.Configured && d.Ok > 0); return m == null ? "O DNS configurado não respondeu" : "Resposta média " + Util.Ms(m.Avg);
                });
                stage(4, "Medindo download e upload", () =>
                {
                    r.Speed = NetTests.Speed(r.Link.Gateway, 8, (d, v) => OnStage(4, StageState.Running, (d == "down" ? "Download " : "Upload ") + v.ToString("0") + " Mbps"), ct);
                    if (r.Speed.DownStart > 0) load.Add(Tuple.Create(r.Speed.DownStart, r.Speed.DownEnd)); if (r.Speed.UpStart > 0) load.Add(Tuple.Create(r.Speed.UpStart, r.Speed.UpEnd));
                    if (!r.Speed.Ok) throw new Exception(r.Speed.Error ?? "servidor de teste sem resposta"); return "↓ " + r.Speed.DownMbps.ToString("0") + "  ↑ " + r.Speed.UpMbps.ToString("0") + " Mbps";
                });
                stage(5, "Conectando aos servidores de jogos", () => { Games.Run(r, m => OnStage(5, StageState.Running, m), ct); return r.Services.Count(s => s.Status == "Conectado") + " de " + r.Services.Count + " serviços conectados"; });
                stage(6, "Verificando NAT, UPnP e portas", () => { r.Nat = NetTests.Nat(r.Link, r.Route, ct); r.Ports = Ports.Listening(); return "NAT: " + r.Nat.Summary; });

                if (nic != null && s0 != null) try { var s1 = nic.GetIPv4Statistics(); r.Link.ErrorsDelta = s1.IncomingPacketsWithErrors - s0.IncomingPacketsWithErrors + s1.OutgoingPacketsWithErrors - s0.OutgoingPacketsWithErrors; r.Link.DiscardsDelta = s1.IncomingPacketsDiscarded - s0.IncomingPacketsDiscarded; } catch { }

                if (cap == null) OnStage(7, StageState.Skipped, r.Capture.Reason);
                else stage(7, "Encerrando a captura", () =>
                {
                    var c = r.Capture; string pcap = cap.Finish(c); if (pcap == null) { c.Reason = cap.Error; throw new Exception(cap.Error); }
                    r.PcapPath = pcap; OnStage(7, StageState.Running, "Analisando com o Wireshark");
                    try { Tshark.Analyze(pcap, c, new Tshark.Context { Local = Tshark.LocalIps(), Macs = Tshark.LocalMacs(), Who = cap.Who, Load = load, Names = Tshark.DnsCache(), Dns = r.Link.Dns, Gateway = r.Link.Gateway, Probes = new HashSet<string>(r.Services.SelectMany(s => s.Endpoints).Concat(r.Regions).Select(e => e.Ip).Concat(new[] { "1.1.1.1", "8.8.8.8", "2606:4700:4700::1111", r.Link.Gateway }).Where(i => i != null)) }, ct); } catch (Exception e) when (!(e is OperationCanceledException)) { c.Reason = e.Message; throw; }
                    return c.Tcp.ToString("N0") + " pacotes TCP · " + c.RetransPct.ToString("0.00") + "% reenviados";
                });
                return End(r, sw);
            }
            finally { if (cap != null) cap.Dispose(); }
        }
        static Report End(Report r, Stopwatch sw) { r.DurationSec = sw.Elapsed.TotalSeconds; Diagnosis.Build(r); return r; }
    }
}
