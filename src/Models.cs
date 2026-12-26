using System;
using System.Collections.Generic;

namespace NetGrid
{
    public enum Sev { Ok = 0, Info = 1, Warn = 2, Crit = 3 }

    /// <summary>Trecho do caminho onde o problema está; colore o diagrama do relatório.</summary>
    public enum Hop { None = 0, Pc = 1, Link = 2, Router = 3, Isp = 4, Remote = 5 }

    public class Finding
    {
        public Sev Severity;
        public Hop Where;
        public string Id, Title, What, Effect, Fix, Confidence;
        public List<string> Evidence = new List<string>();
    }

    public class DiskInfo { public string Letter, Label, Model, Media, Bus, Health; public double TotalGb, FreeGb; public bool System; }

    public class MachineInfo
    {
        public string Name, Maker, Model, Board, Bios, Os, OsBuild, Arch, Cpu, Uptime;
        public int Cores, Threads; public double RamGb, RamUsedPct, CpuPct, UptimeDays;
        public List<string> RamSticks = new List<string>();
        public List<string> Gpus = new List<string>();
        public List<DiskInfo> Disks = new List<DiskInfo>();
        public string TopMemory; public bool Admin;
    }

    public class LinkInfo
    {
        public bool Connected; public string Kind; // "Wi-Fi", "Cabo", "Móvel", "Bluetooth", "Outro"
        public string Adapter, Name, Guid, Mac, Ip, Gateway, DriverVersion, DriverDate, DriverProvider;
        public List<string> Dns = new List<string>();
        public List<string> Ipv6 = new List<string>();
        public int IfIndex; public double LinkMbps; public bool Vpn; public string VpnName; public bool HalfDuplex;
        public string Proxy; public bool TetherUsb; public string AutoTuning;
        public string Ssid, Bssid, Band, Phy; public int Channel, Rssi, SignalPct, Neighbors; public double RxMbps, TxMbps;
        public bool WifiDetailsBlocked; public long ErrorsDelta, DiscardsDelta;
        public bool IsWifi { get { return Kind == "Wi-Fi"; } }
    }

    public class PingStats
    {
        public string Target, Label; public int Sent, Received; public double Avg, Min, Max, P95, Jitter;
        public List<int> Samples = new List<int>(); // -1 = perdido
        public double LossPct { get { return Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent; } }
        public bool Answered { get { return Received > 0; } }
    }

    public class DnsStats { public string Server, Label; public bool Configured; public int Sent, Ok, Slow; public double Avg, Max; public List<string> Details = new List<string>(); }

    public class SpeedInfo
    {
        public bool Ok; public string Error, Source; public double DownMbps, UpMbps; public PingStats DownPing, UpPing, GatewayLoad, GatewayLoadUp;
        public double DownStart, DownEnd, UpStart, UpEnd; // epoch UTC
    }

    public class EndpointResult { public string Host, Role, Ip, Error; public int Port; public bool Ok; public double DnsMs, TcpMs; }
    public class ServiceResult { public string Name, Status, StatusUrl, Ports; public double BestMs; public List<EndpointResult> Endpoints = new List<EndpointResult>(); }

    public class PortEntry { public int Port, Pid; public string Proto, Process, Address, Note; public bool Exposed, Risky; }
    public class NatInfo
    {
        public bool UdpOk, Symmetric, NatTested, Upnp, Cgnat, DoubleNat; public string PublicIp, RouterWanIp, RouterName, Summary, Mapping, SecondRouter;
    }

    public class PeerStat { public string Host, Ip, Process; public long Segments, Retrans, DupAcks, OutOfOrder; public double MBytes; public double RetransPct { get { return Segments == 0 ? 0 : 100.0 * Retrans / Segments; } } }
    public class SlowDns { public string Name, Server; public double Seconds; }

    /// <summary>Tempo para abrir a conexão e, já descontado o caminho, para o servidor dar a primeira resposta. Medianas em ms.</summary>
    public class ServerTime { public string Host, Ip, Process; public int Port, Conns; public double ConnectMs, ReplyMs; }
    public class FailedConn { public string Process, Host, Ip; public int Port, Count; public bool Refused, Lan; }
    public class DnsError { public string Name, Server, Kind; public int Count; }
    public class IpConflict { public string Ip; public List<string> Macs = new List<string>(); public bool Own, Router; }

    public class CaptureStats
    {
        public bool Ran; public string Reason, Method, StopNote; public long Seen, Expected; public bool TimedOut; public double Seconds;
        public long Packets, Tcp, Converted, Duplicates, Undecoded;
        public long InSegs, OutSegs, RetransIn, RetransOut, Fast, Spurious, OutOfOrder, LostSeg, AckLost, DupAckIn, DupAckOut;
        public long WindowFullByRemote, WindowFullByUs, ZeroWindowOurs, ZeroWindowRemote;
        public long SegsIdle, RetransIdle, SegsLoad, RetransLoad;
        public long DnsCount, DnsSlow; public double DnsAvg, DnsMax;
        public List<PeerStat> Peers = new List<PeerStat>(); public List<SlowDns> SlowDnsList = new List<SlowDns>();
        public long Retrans { get { return RetransIn + RetransOut; } }
        public long Segs { get { return InSegs + OutSegs; } }
        public double RetransPct { get { return Segs == 0 ? 0 : 100.0 * Retrans / Segs; } }
        public double IdlePct { get { return SegsIdle == 0 ? 0 : 100.0 * RetransIdle / SegsIdle; } }
        public double LoadPct { get { return SegsLoad == 0 ? 0 : 100.0 * RetransLoad / SegsLoad; } }
        // ---- o que mais a captura conta, além dos reenvios ----
        public long Connects, V6Connects, V6Ok, V6Dead, DnsServFail, DnsRefused, DnsNx, DnsNoAnswer, TooBig; public int TooBigMtu;
        public List<ServerTime> Servers = new List<ServerTime>(); public List<FailedConn> Failed = new List<FailedConn>(); public List<DnsError> DnsErrors = new List<DnsError>();
        public List<IpConflict> Conflicts = new List<IpConflict>(); public List<string> DhcpServers = new List<string>();
        /// <summary>A captura perdeu pacotes que a rede entregou: números menos confiáveis.</summary>
        public bool Incomplete { get { return TimedOut || (Expected > 0 && Seen < Expected * 0.97) || (Tcp > 0 && AckLost > Math.Max(50, Tcp / 200)); } }
    }

    public class Report
    {
        public string Version = App.Version, Client, Technician, Source; /* Source = nome do arquivo, quando a captura veio de outro computador */ public DateTime Start; public double DurationSec;
        public MachineInfo Machine = new MachineInfo(); public LinkInfo Link = new LinkInfo();
        public PingStats Gateway; public List<PingStats> Internet = new List<PingStats>(); public List<string> Route = new List<string>();
        public int Mtu; public bool Ipv6Ok; public List<DnsStats> Dns = new List<DnsStats>(); public SpeedInfo Speed = new SpeedInfo();
        public List<ServiceResult> Services = new List<ServiceResult>(); public List<EndpointResult> Regions = new List<EndpointResult>();
        public NatInfo Nat = new NatInfo(); public List<PortEntry> Ports = new List<PortEntry>(); public CaptureStats Capture = new CaptureStats();
        public List<Finding> Findings = new List<Finding>(); public List<string> Errors = new List<string>();
        [System.Web.Script.Serialization.ScriptIgnore] public string PcapPath;

        public Sev Worst { get { var w = Sev.Ok; foreach (var f in Findings) if (f.Severity > w) w = f.Severity; return w; } }
        public int CountProblems { get { int n = 0; foreach (var f in Findings) if (f.Severity >= Sev.Warn) n++; return n; } }
    }
}
