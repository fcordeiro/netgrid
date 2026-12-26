using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>Observa o computador por alguns segundos e aponta quem o está deixando lento.</summary>
    public static class Perf
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [DllImport("ntdll.dll")] static extern int RtlAdjustPrivilege(int priv, bool on, bool thread, out bool old);
        public static void Privilege(int n) { bool o; try { RtlAdjustPrivilege(n, true, false, out o); } catch { } }
        internal static T Query<T>(int cls, Func<IntPtr, T> read, int len = 1 << 20) where T : class
        {
            int need; while (len > 0 && len < 1 << 28) { IntPtr b = Marshal.AllocHGlobal(len); try { int st = NtQuerySystemInformation(cls, b, len, out need); if (st == 0) return read(b); if (st != unchecked((int)0xC0000004)) return null; len = Math.Max(len * 2, need + (1 << 18)); } finally { Marshal.FreeHGlobal(b); } } return null;
        }
        class P { public int Pid; public string Name; public long Born, Cpu, Io, Faults, Private; }
        static Dictionary<int, P> Snap() { return Query(5, b => { var d = new Dictionary<int, P>(); IntPtr p = b; while (true) { int nl = Marshal.ReadInt16(p, 0x38); IntPtr ns = Marshal.ReadIntPtr(p, 0x40); int id = (int)Marshal.ReadIntPtr(p, 0x50); if (id != 0) d[id] = new P { Pid = id, Name = ns == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(ns, nl / 2), Born = Marshal.ReadInt64(p, 0x20), Cpu = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30), Io = Marshal.ReadInt64(p, 0xE8) + Marshal.ReadInt64(p, 0xF0), Faults = (uint)Marshal.ReadInt32(p, 0x10), Private = Marshal.ReadInt64(p, 8) }; int nx = Marshal.ReadInt32(p); if (nx == 0) break; p += nx; } return d; }) ?? new Dictionary<int, P>(); }
        /// <summary>Tempo total e tempo gasto por drivers (DPC e interrupções), somados em todos os núcleos.</summary>
        static long[] Kernel() { int n = Environment.ProcessorCount; return Query(8, b => { var r = new long[2]; for (int i = 0; i < n; i++) { var p = b + i * 48; r[0] += Marshal.ReadInt64(p, 8) + Marshal.ReadInt64(p, 16); r[1] += Marshal.ReadInt64(p, 24) + Marshal.ReadInt64(p, 32); } return r; }, n * 48) ?? new long[2]; }

        static readonly Dictionary<string, string> Nice = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "MsMpEng.exe", "Antivírus do Windows" }, { "TiWorker.exe", "Windows Update (instalando)" }, { "TrustedInstaller.exe", "Windows Update (instalando)" }, { "SearchIndexer.exe", "Indexação de busca do Windows" }, { "SearchProtocolHost.exe", "Indexação de busca do Windows" }, { "CompatTelRunner.exe", "Telemetria do Windows" }, { "System", "Sistema e drivers" }, { "Memory Compression", "Memória comprimida do Windows" }, { "dwm.exe", "Desenho das janelas do Windows" }, { "explorer.exe", "Área de trabalho e pastas" }, { "WmiPrvSE.exe", "Consultas de sistema (WMI)" }, { "backgroundTaskHost.exe", "Tarefas de aplicativos" } };
        public class Use { public string Name; public double Cpu, Io, Faults, Private; } // Cpu em % da máquina inteira, Io e Faults por segundo
        public static volatile List<Bar> Live = new List<Bar>();
        static Bar CpuBar(Use u) { return new Bar { Name = u.Name, Value = u.Cpu, Text = u.Cpu.ToString("0.0") + "% do processador", Sub = Util.Bytes(u.Io) + "/s lidos e gravados", Sev = u.Cpu >= 40 ? Sev.Warn : Sev.Ok }; }

        class Extra { public double DiskBusy, DiskMs, Limit = 100, Passive = 100, Temp; public string DiskName = "", GpuWho; public double Gpu; }
        static Extra Side(CancellationToken ct, Func<bool> more)
        {
            var x = new Extra(); Func<Dictionary<string, double[]>> disk = () => Util.Wmi("SELECT Name,PercentIdleTime,Timestamp_Sys100NS,AvgDisksecPerTransfer,AvgDisksecPerTransfer_Base,Frequency_PerfTime FROM Win32_PerfRawData_PerfDisk_PhysicalDisk WHERE Name<>'_Total'").GroupBy(o => o.S("Name")).ToDictionary(g => g.Key, g => { var o = g.First(); return new[] { o.D("PercentIdleTime"), o.D("Timestamp_Sys100NS"), o.D("AvgDisksecPerTransfer"), o.D("AvgDisksecPerTransfer_Base"), o.D("Frequency_PerfTime") }; });
            var a = disk(); do
            {
                foreach (var o in Util.Wmi("SELECT PercentPerformanceLimit FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'")) { double v = o.D("PercentPerformanceLimit"); if (v > 0) x.Limit = Math.Min(x.Limit, v); }
                foreach (var o in Util.Wmi("SELECT Temperature,PercentPassiveLimit FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation")) { double v = o.D("PercentPassiveLimit"), t = o.D("Temperature") - 273; if (v > 0) x.Passive = Math.Min(x.Passive, v); if (t > x.Temp && t < 130) x.Temp = t; }
                var g = Util.Wmi("SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine WHERE UtilizationPercentage > 0").Select(o => new { M = Regex.Match(o.S("Name"), @"^pid_(\d+)_.*phys_(\d+)_eng_(\d+)"), V = o.D("UtilizationPercentage") }).Where(o => o.M.Success).GroupBy(o => o.M.Groups[2].Value + "/" + o.M.Groups[3].Value).Select(q => new { Sum = q.Sum(o => o.V), Top = q.OrderByDescending(o => o.V).First().M.Groups[1].Value }).OrderByDescending(q => q.Sum).FirstOrDefault();
                if (g != null && g.Sum > x.Gpu) { x.Gpu = Math.Min(100, g.Sum); try { x.GpuWho = Process.GetProcessById(int.Parse(g.Top)).ProcessName; } catch { } } for (int i = 0; i < 30 && more() && !ct.IsCancellationRequested; i++) Thread.Sleep(100);
            } while (more() && !ct.IsCancellationRequested);
            var b = disk(); foreach (var k in b.Keys.Where(a.ContainsKey)) { double[] p = a[k], q = b[k]; double dt = q[1] - p[1], n = q[3] - p[3]; if (dt <= 0) continue; double busy = Math.Max(0, Math.Min(100, 100 - 100 * (q[0] - p[0]) / dt)), ms = n > 0 && q[4] > 0 ? (q[2] - p[2]) / q[4] / n * 1000 : 0; if (busy >= x.DiskBusy) { x.DiskBusy = busy; x.DiskMs = ms; x.DiskName = Regex.Replace(k, @"^\d+\s*", ""); } } return x;
        }

        public static List<Item> Watch(Action<string> log, CancellationToken ct) { return Watch(log, ct, 30); }
        public static List<Item> Watch(Action<string> log, CancellationToken ct, int seconds)
        {
            Live = new List<Bar>(); log("Observando por " + seconds + " segundos. Continue usando o computador do jeito que costuma travar."); var svc = Util.Wmi("SELECT DisplayName,ProcessId FROM Win32_Service WHERE ProcessId > 0").GroupBy(o => (int)o.D("ProcessId")).ToDictionary(g => g.Key, g => "Serviço: " + g.First().S("DisplayName") + (g.Count() > 1 ? " e mais " + (g.Count() - 1) : "")); int self = Process.GetCurrentProcess().Id;
            Func<P, string> name = p => { string n; return p.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) && svc.TryGetValue(p.Pid, out n) || Nice.TryGetValue(p.Name, out n) ? n : Regex.Replace(p.Name, @"\.exe$", "", RegexOptions.IgnoreCase); };
            var use = new Dictionary<string, Use>(); double load = 0, peak = 0; int hot = 0, ticks = 0; bool going = true; var side = Task.Factory.StartNew(() => Side(ct, () => going), TaskCreationOptions.LongRunning); var k0 = Kernel(); var last = Snap(); var sw = Stopwatch.StartNew(); double at = 0; int cores = Environment.ProcessorCount;
            try
            {
                while (sw.Elapsed.TotalSeconds < seconds)
                {
                    ct.ThrowIfCancellationRequested(); double l = SystemInfo.CpuLoad(1000); load += l; peak = Math.Max(peak, l); if (l > 80) hot++; ticks++; var now = Snap(); double t = sw.Elapsed.TotalSeconds; at = t;
                    foreach (var p in now.Values) { if (p.Pid == self) continue; P o; if (!last.TryGetValue(p.Pid, out o) || o.Born != p.Born) o = new P(); string n = name(p); Use u; if (!use.TryGetValue(n, out u)) use[n] = u = new Use { Name = n }; u.Cpu += Math.Max(0, p.Cpu - o.Cpu); u.Io += Math.Max(0, p.Io - o.Io); u.Faults += Math.Max(0, p.Faults - o.Faults); }
                    foreach (var u in use.Values) u.Private = 0; foreach (var p in now.Values) { Use u; if (use.TryGetValue(name(p), out u)) u.Private += p.Private; } last = now;
                    Live = use.Values.Select(u => new Use { Name = u.Name, Cpu = u.Cpu / 1e7 / t / cores * 100, Io = u.Io / t }).OrderByDescending(u => u.Cpu).Take(7).Select(CpuBar).ToList(); Maintenance.Progress(Math.Min(100, 100 * t / seconds));
                }
            }
            finally { going = false; }
            var k1 = Kernel(); var ex = side.Result; var all = use.Values.Select(u => new Use { Name = u.Name, Cpu = u.Cpu / 1e7 / at / cores * 100, Io = u.Io / at, Faults = u.Faults / at, Private = u.Private }).ToList(); double drv = k1[0] > k0[0] ? 100.0 * (k1[1] - k0[1]) / (k1[0] - k0[0]) : 0; var ms = new SystemInfo.MemStatus(); SystemInfo.GlobalMemoryStatusEx(ms);
            return Verdict(all, load / Math.Max(1, ticks), peak, 100.0 * hot / Math.Max(1, ticks), drv, 100.0 * ms.AvailPhys / ms.TotalPhys, ex.DiskBusy, ex.DiskMs, ex.DiskName, Math.Min(ex.Limit, ex.Passive), ex.Passive < 100, ex.Temp, ex.Gpu, ex.GpuWho, cores);
        }

        /// <summary>Regras da conclusão, separadas da medição para poderem ser testadas.</summary>
        public static List<Item> Verdict(List<Use> all, double cpu, double peak, double hot, double drv, double freeMem, double diskBusy, double diskMs, string disk, double limit, bool heat, double temp, double gpu, string gpuWho, int cores)
        {
            var l = new List<Item>(); Action<Sev, string, string> add = (s, n, d) => l.Add(new Item { Name = n, Detail = d, Sev = s, Locked = true }); var byCpu = all.OrderByDescending(u => u.Cpu).ToList(); var top = byCpu.FirstOrDefault() ?? new Use { Name = "?" }; var io = all.OrderByDescending(u => u.Io).FirstOrDefault() ?? top; double faults = all.Sum(u => u.Faults);
            if (cpu >= 70 || hot >= 40) add(cpu >= 90 ? Sev.Crit : Sev.Warn, "O processador está no limite", "Uso médio de " + cpu.ToString("0") + "%. Quem mais usa: " + string.Join(", ", byCpu.Take(3).Select(u => u.Name + " (" + u.Cpu.ToString("0") + "%)")) + ". Feche o que não estiver usando ou espere a tarefa acabar.");
            else if (top.Cpu * cores >= 85 && cores > 2) add(Sev.Info, top.Name + " ocupa um núcleo inteiro do processador", "O computador ainda tem folga, mas este programa pode estar lento ou preso. Se ele não estiver fazendo nada importante, feche e abra de novo.");
            if (drv >= 5) add(drv >= 15 ? Sev.Crit : Sev.Warn, "Drivers consomem " + drv.ToString("0") + "% do processador", "O normal é menos de 2%. Use “Travadinhas e estalos de áudio” para descobrir qual driver é o responsável.");
            if (limit < 95) add(limit < 70 ? Sev.Crit : Sev.Warn, "O processador está sendo segurado a " + limit.ToString("0") + "% da velocidade", heat ? "O motivo é calor" + (temp > 0 ? ": sensor em " + temp.ToString("0") + " °C" : "") + ". Limpe as saídas de ar, apoie o notebook em superfície dura e, se tiver anos de uso, troque a pasta térmica." : "Costuma ser calor, plano de energia ou carregador fraco. Confira se o carregador é o original e se o plano de energia não é o de economia."); else if (temp >= 95) add(Sev.Warn, "Sensor de temperatura em " + temp.ToString("0") + " °C", "O processador ainda não reduziu a velocidade, mas está perto do limite. Verifique a ventilação.");
            if (freeMem < 12 || faults > 1500 && freeMem < 25) add(freeMem < 6 ? Sev.Crit : Sev.Warn, "Falta memória", "Só " + freeMem.ToString("0") + "% da RAM está livre, e o Windows usa o disco no lugar dela. Quem mais ocupa: " + string.Join(", ", all.OrderByDescending(u => u.Private).Take(3).Select(u => u.Name + " (" + Util.Bytes(u.Private) + ")")) + ".");
            if (diskBusy >= 70 || diskMs >= 40 && diskBusy >= 25) add(diskBusy >= 95 && diskMs >= 40 ? Sev.Crit : Sev.Warn, "O disco " + disk + " está sobrecarregado", "Ocupado " + diskBusy.ToString("0") + "% do tempo, com espera média de " + Util.Ms(diskMs) + " por operação. Quem mais lê e grava: " + io.Name + " (" + Util.Bytes(io.Io) + "/s). Se isso for constante, confira “Saúde dos discos”.");
            if (gpu >= 90) add(Sev.Info, "A placa de vídeo está no limite", (gpuWho ?? "Um programa") + " usa quase toda a placa. É normal em jogos; fora deles, feche o programa.");
            if (!l.Any(i => i.Sev >= Sev.Warn)) l.Insert(0, new Item { Name = "Nada está segurando o computador agora", Detail = "Se a lentidão vai e volta, repita a observação no momento em que ela acontecer.", Sev = Sev.Ok, Locked = true });
            add(Sev.Ok, "Medição", "Processador " + cpu.ToString("0") + "% (pico " + peak.ToString("0") + "%) · memória livre " + freeMem.ToString("0") + "% · disco " + disk + " ocupado " + diskBusy.ToString("0") + "% · placa de vídeo " + gpu.ToString("0") + "% · drivers " + drv.ToString("0.0") + "%" + (temp > 0 ? " · sensor " + temp.ToString("0") + " °C" : "")); return l.OrderByDescending(i => i.Sev).ToList();
        }
    }

    /// <summary>Peças que poderiam render mais do que rendem hoje.</summary>
    public static class Parts
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string dev, int n, byte[] d, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsExW(string dev, int mode, byte[] d, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out int inst, string id, int flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out int parent, int inst, int flags);
        [StructLayout(LayoutKind.Sequential)] struct Key { public Guid F; public int Id; }
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_PropertyW(int inst, ref Key k, out int type, byte[] buf, ref int size, int flags);
        [DllImport("powrprof.dll")] static extern int PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern int PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid sub, ref Guid set, out int v);
        static int Pci(int inst, int id) { var k = new Key { F = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Id = id }; int t, n = 4; var b = new byte[4]; return CM_Get_DevNode_PropertyW(inst, ref k, out t, b, ref n, 0) == 0 && n > 0 ? BitConverter.ToInt32(b, 0) : 0; }
        /// <summary>Ligação PCI Express: velocidade e pistas em uso, e o máximo da peça.</summary>
        static int[] Link(string pnp) { int i; if (CM_Locate_DevNodeW(out i, pnp, 0) != 0) return null; for (int k = 0; k < 3; k++) { var r = new[] { Pci(i, 9), Pci(i, 10), Pci(i, 11), Pci(i, 12) }; if (r[2] > 0 && r[3] > 0 && r[0] > 0) return r; int p; if (CM_Get_Parent(out p, i, 0) != 0) return null; i = p; } return null; }
        public static bool Laptop { get { return Util.Wmi("SELECT EstimatedChargeRemaining FROM Win32_Battery").Any(); } }
        public static volatile List<Bar> Bars = new List<Bar>();
        /// <summary>Velocidade escrita no código do pente, como em CMK16GX4M2B3200C16 ou F4-3600C16.</summary>
        public static int Rated(string part) { var m = Regex.Match(part ?? "", @"(?<!\d)([2-9]\d{3})\s?-?C(?:L)?\d{2}(?!\d)", RegexOptions.IgnoreCase); int n; return m.Success && int.TryParse(m.Groups[1].Value, out n) && n >= 2133 && n <= 9000 ? n : 0; }

        public static List<Item> Check(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); var bars = new List<Bar>(); bool lap = Laptop; Action<Sev, string, string, string> add = (s, n, d, open) => l.Add(new Item { Name = n, Detail = d, Sev = s, Tag = open, Locked = open == null }); Func<double, double, double> pct = (a, b) => b <= 0 ? 0 : Math.Min(100, 100 * a / b);
            // memória
            var ram = Util.Wmi("SELECT BankLabel,DeviceLocator,Capacity,Speed,ConfiguredClockSpeed,PartNumber,SMBIOSMemoryType FROM Win32_PhysicalMemory").ToList();
            if (ram.Count > 0)
            {
                double now = ram.Min(o => o.D("ConfiguredClockSpeed")), max = ram.Min(o => Math.Max(o.D("Speed"), Rated(o.S("PartNumber")))); bool solder = ram.All(o => new[] { 27, 28, 29, 30, 35 }.Contains((int)o.D("SMBIOSMemoryType"))); if (now > 0) bars.Add(new Bar { Name = "Velocidade da memória", Value = pct(now, max), Text = now.ToString("0") + " MHz", Sub = "o pente aceita " + max.ToString("0") + " MHz", Sev = max > now * 1.05 && !lap ? Sev.Warn : max > now * 1.05 ? Sev.Info : Sev.Ok });
                if (now > 0 && max > now * 1.05) add(lap ? Sev.Info : Sev.Warn, "Memória a " + now.ToString("0") + " MHz, e os pentes aceitam " + max.ToString("0"), lap ? "Em notebook isso quase sempre é o limite do processador ou do fabricante, e não há o que ajustar." : "Entre na BIOS e ligue o perfil XMP, EXPO ou DOCP. Se o processador não suportar essa velocidade, use a maior que ele aceitar.", null);
                var ch = ram.Select(o => Regex.Match(o.S("BankLabel") + " " + o.S("DeviceLocator"), @"(?:CHANNEL\s*|Channel|\bDIMM[_ ]?|ChannelDimm)([A-H])", RegexOptions.IgnoreCase)).Select(m => m.Success ? m.Groups[1].Value.ToUpper() : null).ToList(); bool known = ch.All(c => c != null); int used = known ? ch.Distinct().Count() : ram.Count; double slots = Util.Wmi("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(o => o.D("MemoryDevices")); string free = slots > ram.Count ? " Há " + (slots - ram.Count) + (slots - ram.Count == 1 ? " encaixe livre." : " encaixes livres.") : "";
                if (!solder) { bool one = ram.Count == 1 || known && used == 1; bars.Add(new Bar { Name = "Canais de memória", Value = one ? 50 : 100, Text = one ? "1 canal" : "2 canais ou mais", Sub = ram.Count + (ram.Count == 1 ? " pente" : " pentes"), Sev = one ? Sev.Warn : Sev.Ok }); if (one) add(Sev.Warn, ram.Count == 1 ? "Só um pente de memória" : "Os pentes estão no mesmo canal", (ram.Count == 1 ? "Com dois pentes iguais, a memória trabalha em dois canais e transfere o dobro. Ajuda muito em jogos com vídeo integrado." : "Mude um dos pentes de encaixe, conforme o manual da placa-mãe (em geral, o segundo e o quarto).") + free, null); else if (ram.Select(o => o.D("Capacity")).Distinct().Count() > 1) add(Sev.Info, "Pentes de memória de tamanhos diferentes", string.Join(" + ", ram.Select(o => Util.Bytes(o.D("Capacity")))) + ". Só a parte igual trabalha em dois canais; o resto fica em um. A perda é pequena no dia a dia." + free, null); }
            }
            ct.ThrowIfCancellationRequested(); Maintenance.Progress(35);
            // telas
            var dev = new byte[840]; int scr = 0; var native = new HashSet<string>(); foreach (var o in Util.Wmi("SELECT * FROM WmiMonitorListedSupportedSourceModes WHERE Active=TRUE", @"root\wmi")) try { var ms = (System.Management.ManagementBaseObject[])o["MonitorSourceModes"]; int pi = (int)o.D("PreferredMonitorSourceModeIndex"); if (pi < ms.Length) native.Add(ms[pi].D("HorizontalActivePixels") + "x" + ms[pi].D("VerticalActivePixels")); } catch { }
            for (int i = 0; ; i++) { Array.Clear(dev, 0, 840); BitConverter.GetBytes(840).CopyTo(dev, 0); if (!EnumDisplayDevicesW(null, i, dev, 0)) break; if ((BitConverter.ToInt32(dev, 324) & 1) == 0) continue; string nm = Encoding.Unicode.GetString(dev, 4, 64).TrimEnd('\0'); nm = nm.Split('\0')[0]; Func<int, int[]> mode = m => { var b = new byte[220]; b[68] = 220; return EnumDisplaySettingsExW(nm, m, b, 0) ? new[] { BitConverter.ToInt32(b, 172), BitConverter.ToInt32(b, 176), BitConverter.ToInt32(b, 184), BitConverter.ToInt32(b, 180) } : null; }; var c = mode(-1); if (c == null) continue; scr++; int best = c[2], bw = c[0], bh = c[1]; for (int m = 0; m < 4000; m++) { var q = mode(m); if (q == null) break; if (q[0] == c[0] && q[1] == c[1] && (q[3] & 2) == 0) best = Math.Max(best, q[2]); if ((long)q[0] * q[1] > (long)bw * bh) { bw = q[0]; bh = q[1]; } }
                bool slow = best >= c[2] + 9; bars.Add(new Bar { Name = "Tela " + scr, Value = pct(c[2], best), Text = c[2] + " Hz", Sub = c[0] + " × " + c[1] + (slow ? ", aceita " + best + " Hz" : ", no máximo"), Sev = slow ? Sev.Warn : Sev.Ok }); if (slow) add(Sev.Warn, "A tela " + scr + " aceita " + best + " Hz e está em " + c[2], "Marque para abrir o ajuste do Windows e escolha a taxa maior em Vídeo avançado. A imagem fica mais fluida.", "ms-settings:display-advanced"); if (native.Contains(bw + "x" + bh) && !native.Contains(c[0] + "x" + c[1])) add(Sev.Info, "A tela " + scr + " não usa a resolução máxima", "Está em " + c[0] + " × " + c[1] + " e aceita até " + bw + " × " + bh + ". Marque para abrir o ajuste.", "ms-settings:display"); }
            ct.ThrowIfCancellationRequested(); Maintenance.Progress(60);
            // ligações PCI Express
            foreach (var o in Util.Wmi("SELECT Model,PNPDeviceID,InterfaceType FROM Win32_DiskDrive")) { var k = Link(o.S("PNPDeviceID")); if (k == null) continue; bool lanes = k[1] < k[3], sp = k[0] < k[2]; bars.Add(new Bar { Name = o.S("Model"), Note = "SSD", Value = pct(Math.Pow(2, k[0]) * k[1], Math.Pow(2, k[2]) * k[3]), Text = "PCIe " + k[0] + ".0 x" + k[1], Sub = lanes || sp ? "aceita " + k[2] + ".0 x" + k[3] : "no máximo", Sev = lanes && !lap ? Sev.Warn : lanes || sp ? Sev.Info : Sev.Ok }); if (lanes || sp) add(lanes && !lap ? Sev.Warn : Sev.Info, "SSD " + o.S("Model") + " em encaixe mais lento que ele", "Ligado em PCIe " + k[0] + ".0 x" + k[1] + " e aceita " + k[2] + ".0 x" + k[3] + ". " + (lap ? "Em notebook costuma ser o limite do encaixe." : "Veja no manual da placa-mãe se há um encaixe M.2 mais rápido.") + " No uso comum a diferença é pequena.", null); }
            foreach (var o in Util.Wmi("SELECT Name,PNPDeviceID FROM Win32_VideoController").Where(x => x.S("PNPDeviceID").StartsWith("PCI", StringComparison.OrdinalIgnoreCase))) { var k = Link(o.S("PNPDeviceID")); if (k == null || lap || k[1] >= k[3]) continue; bars.Add(new Bar { Name = o.S("Name"), Value = pct(k[1], k[3]), Text = "x" + k[1], Sub = "aceita x" + k[3], Sev = Sev.Warn }); add(Sev.Warn, "Placa de vídeo usando " + k[1] + " de " + k[3] + " pistas", "Confira se ela está no encaixe principal, bem encaixada, e se outro cartão ou SSD não divide as pistas com ela.", null); }
            // energia
            IntPtr sch; if (PowerGetActiveScheme(IntPtr.Zero, out sch) == 0) { var sub = new Guid("54533251-82be-4824-96c1-47b60b740d00"); var set = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec"); int v; if (PowerReadACValueIndex(IntPtr.Zero, sch, ref sub, ref set, out v) == 0 && v > 0) { bars.Add(new Bar { Name = "Limite do processador", Value = v, Text = v + "%", Sub = "no plano de energia, na tomada", Sev = v < 100 ? Sev.Warn : Sev.Ok }); if (v < 100) add(v < 90 ? Sev.Warn : Sev.Info, "O plano de energia limita o processador a " + v + "%", v == 99 ? "Alguém pode ter feito isso de propósito para esquentar menos: 99% desliga o turbo. Marque para abrir as opções de energia." : "Marque para abrir as opções de energia e volte o estado máximo do processador para 100%.", "control:powercfg.cpl"); } }
            Bars = bars; l = l.OrderByDescending(i => i.Sev).ToList(); if (!l.Any(i => i.Sev >= Sev.Warn)) l.Insert(0, new Item { Name = "Nenhuma peça desperdiçada", Detail = "O que dá para ajustar já está no máximo.", Locked = true }); Maintenance.Progress(100); return l;
        }
        public static void Open(List<Item> sel, Action<string> log, CancellationToken ct) { foreach (var t in sel.Select(i => (string)i.Tag).Distinct()) { if (t.StartsWith("control:")) Process.Start(Util.Sys("control.exe"), t.Substring(8)); else Process.Start(new ProcessStartInfo(t) { UseShellExecute = true }); log("Ajuste aberto. Depois de mudar, analise de novo."); } }
    }
}
