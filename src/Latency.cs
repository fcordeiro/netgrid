using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace NetGrid
{
    /// <summary>
    /// Tempo que cada driver segura o processador (rotinas DPC e de interrupção), medido pelo rastreamento do próprio Windows.
    /// Enquanto um driver roda nesse nível, nada mais anda: é o que causa estalos no som e travadinhas em jogos.
    /// </summary>
    public static class Latency
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong h, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong h, string name, IntPtr props, int code);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ulong OpenTraceW(IntPtr log);
        [DllImport("advapi32.dll")] static extern int ProcessTrace([In] ulong[] h, int n, IntPtr a, IntPtr b);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong h);
        delegate void OnEvent(IntPtr rec);
        const string Session = "NetGrid latencia"; static readonly Guid PerfInfo = new Guid("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");

        public class Module { public ulong Base, End; public string Path; }
        public static List<Module> Modules()
        {
            Perf.Privilege(20); return Perf.Query(11, b => { int n = Marshal.ReadInt32(b); var l = new List<Module>(); for (int i = 0; i < n; i++) { var p = b + 8 + i * 296; ulong a = (ulong)Marshal.ReadInt64(p, 16); var s = new byte[256]; Marshal.Copy(p + 40, s, 0, 256); string f = Encoding.Default.GetString(s).Split('\0')[0]; l.Add(new Module { Base = a, End = a + (uint)Marshal.ReadInt32(p, 24), Path = Real(f) }); } return l; }) ?? new List<Module>();
        }
        static string Real(string f) { string w = Environment.GetFolderPath(Environment.SpecialFolder.Windows); if (f.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return w + f.Substring(11); if (f.StartsWith(@"\??\")) return f.Substring(4); if (f.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase)) return Path.GetPathRoot(w).TrimEnd('\\') + f; return f.IndexOf('\\') < 0 ? Path.Combine(w, @"System32\drivers", f) : f; }

        public class Row { public string File, Name; public double Max, Total; public int Count, Slow; } // Max em µs, Total em ms, Slow = quantas passaram de 1 ms
        static readonly Dictionary<ulong, Row> rows = new Dictionary<ulong, Row>(); static double freq; static int events;
        static void Got(IntPtr r)
        {
            try
            {
                if (Marshal.ReadInt32(r, 24) != unchecked((int)0xce1dbfb4)) return; int op = Marshal.ReadByte(r, 45); if (op < 66 || op > 69) return; if ((ushort)Marshal.ReadInt16(r, 86) < 16) return; IntPtr d = Marshal.ReadIntPtr(r, 96); long end = Marshal.ReadInt64(r, 16), start = Marshal.ReadInt64(d); ulong fn = (ulong)Marshal.ReadInt64(d, 8); double us = (end - start) / freq * 1e6; if (us < 0 || us > 5e6) return;
                lock (rows) { Row w; if (!rows.TryGetValue(fn, out w)) rows[fn] = w = new Row(); w.Count++; w.Total += us / 1000; if (us > w.Max) w.Max = us; if (us >= 1000) w.Slow++; events++; }
            }
            catch { }
        }
        static readonly OnEvent keep = Got;
        static IntPtr Props() { int n = 120 + 512; var p = Marshal.AllocHGlobal(n); for (int i = 0; i < n; i++) Marshal.WriteByte(p, i, 0); Marshal.WriteInt32(p, 0, n); Marshal.Copy(Guid.NewGuid().ToByteArray(), 0, p + 24, 16); Marshal.WriteInt32(p, 40, 1); Marshal.WriteInt32(p, 44, 0x20000); Marshal.WriteInt32(p, 48, 256); Marshal.WriteInt32(p, 52, 32); Marshal.WriteInt32(p, 56, 128); Marshal.WriteInt32(p, 64, 0x02000100); Marshal.WriteInt32(p, 68, 1); Marshal.WriteInt32(p, 72, 0x60); Marshal.WriteInt32(p, 116, 120); return p; }
        static void Stop() { var p = Props(); try { ControlTraceW(0, Session, p, 1); } finally { Marshal.FreeHGlobal(p); } }

        static readonly Dictionary<string, string> Hint = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "dxgkrnl.sys", "Núcleo de vídeo do Windows: o responsável costuma ser o driver da placa de vídeo. Atualize pelo site da NVIDIA, AMD ou Intel." }, { "dxgmms2.sys", "Núcleo de vídeo do Windows: atualize o driver da placa de vídeo." }, { "nvlddmkm.sys", "Driver da NVIDIA. Faça uma instalação limpa da versão mais nova." }, { "amdkmdag.sys", "Driver da AMD. Atualize pelo AMD Software ou pelo fabricante do notebook." }, { "ndis.sys", "Rede: atualize o driver do Wi-Fi ou da placa de rede. Para confirmar, meça com o Wi-Fi desligado." }, { "tcpip.sys", "Rede: o responsável costuma ser o driver do Wi-Fi, da placa de rede ou uma VPN." }, { "storport.sys", "Disco: confira a saúde dele e o driver da controladora." }, { "stornvme.sys", "SSD: confira a saúde dele e procure atualização de firmware do fabricante." }, { "USBXHCI.SYS", "USB: teste sem os aparelhos ligados, um a um. Hubs e receptores sem fio são os suspeitos comuns." }, { "HDAudBus.sys", "Som: atualize o driver de áudio do fabricante." }, { "portcls.sys", "Som: atualize o driver de áudio do fabricante." }, { "ACPI.sys", "Energia e BIOS: atualize a BIOS. Programas de controle de ventoinha e RGB também causam isso." }, { "Wdf01000.sys", "Base usada por vários drivers. Desconecte aparelhos USB e atualize os drivers do fabricante." }, { "ntoskrnl.exe", "Núcleo do Windows, geralmente a serviço de outro driver da lista." } };
        static string Who(string f) { try { var v = FileVersionInfo.GetVersionInfo(f); string d = (v.FileDescription ?? "").Trim(), c = (v.CompanyName ?? "").Trim(); return d == "" ? Path.GetFileName(f) : d + (c == "" || c.StartsWith("Microsoft") ? "" : ", " + c); } catch { return Path.GetFileName(f); } }
        public static volatile List<Bar> Live = new List<Bar>();
        static List<Row> Group(List<Module> mods) { lock (rows) return rows.Select(k => { var m = mods.FirstOrDefault(x => x.Base != 0 && k.Key >= x.Base && k.Key < x.End); return new { F = m == null ? "?" : m.Path, k.Value }; }).GroupBy(x => x.F, StringComparer.OrdinalIgnoreCase).Select(g => new Row { File = g.Key, Name = g.Key == "?" ? "Não identificado" : Path.GetFileName(g.Key), Max = g.Max(x => x.Value.Max), Total = g.Sum(x => x.Value.Total), Count = g.Sum(x => x.Value.Count), Slow = g.Sum(x => x.Value.Slow) }).OrderByDescending(r => r.Max).ToList(); }
        static string Us(double u) { return u >= 1000 ? (u / 1000).ToString("0.0") + " ms" : u.ToString("0") + " µs"; }
        static Sev Rate(double us) { return us >= 4000 ? Sev.Crit : us >= 1000 ? Sev.Warn : Sev.Ok; }

        public static List<Item> Measure(Action<string> log, CancellationToken ct) { return Measure(log, ct, 30); }
        public static List<Item> Measure(Action<string> log, CancellationToken ct, int seconds)
        {
            lock (rows) { rows.Clear(); events = 0; } Live = new List<Bar>(); long f; QueryPerformanceFrequency(out f); freq = f; var mods = Modules(); if (mods.All(m => m.Base == 0)) throw new Exception("o Windows não informou os endereços dos drivers. Abra o NetGrid como administrador.");
            Stop(); ulong h; var p = Props(); int e; try { e = StartTraceW(out h, Session, p); } finally { Marshal.FreeHGlobal(p); } if (e != 0) throw new Exception(e == 5 ? "o rastreamento do Windows exige administrador" : e == 1450 ? "há muitos rastreamentos ativos. Feche outros programas de medição e tente de novo" : "o Windows não iniciou o rastreamento (código " + e + ")");
            IntPtr lf = Marshal.AllocHGlobal(448), nm = Marshal.StringToHGlobalUni(Session); ulong t = ulong.MaxValue; Thread pump = null;
            try
            {
                for (int i = 0; i < 448; i++) Marshal.WriteByte(lf, i, 0); Marshal.WriteIntPtr(lf, 8, nm); Marshal.WriteInt32(lf, 28, 0x10000000 | 0x1000 | 0x100); Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(keep));
                t = OpenTraceW(lf); if (t == ulong.MaxValue) throw new Exception("o rastreamento não pôde ser lido (código " + Marshal.GetLastWin32Error() + ")"); ulong tt = t; pump = new Thread(() => ProcessTrace(new[] { tt }, 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true }; pump.Start();
                log("Medindo por " + seconds + " segundos. Deixe tocando uma música ou o jogo que costuma travar."); var sw = Stopwatch.StartNew(); while (sw.Elapsed.TotalSeconds < seconds) { ct.ThrowIfCancellationRequested(); Thread.Sleep(500); Live = Group(mods).Take(8).Select(r => new Bar { Name = r.Name, Note = r.Count.ToString("N0") + " chamadas", Value = r.Max, Text = Us(r.Max) + " no pior caso", Sub = r.Total.ToString("0") + " ms no total", Sev = Rate(r.Max) }).ToList(); Maintenance.Progress(100 * sw.Elapsed.TotalSeconds / seconds); }
            }
            finally { Stop(); if (pump != null) pump.Join(4000); if (t != ulong.MaxValue) CloseTrace(t); if (pump == null || !pump.IsAlive) { Marshal.FreeHGlobal(lf); Marshal.FreeHGlobal(nm); } }
            if (events == 0) throw new Exception("nenhum evento chegou. Outro programa pode estar usando o rastreamento do Windows"); return Verdict(Group(mods), seconds);
        }
        [DllImport("kernel32.dll")] static extern bool QueryPerformanceFrequency(out long f);

        public static List<Item> Verdict(List<Row> g, int seconds)
        {
            var l = new List<Item>(); double max = g.Count == 0 ? 0 : g.Max(r => r.Max); foreach (var r in g.Where(x => x.Max >= 1000).Take(6)) { string h; if (!Hint.TryGetValue(r.Name, out h)) h = "Atualize este driver pelo site do fabricante do aparelho."; l.Add(new Item { Name = r.Name + " segurou o processador por " + Us(r.Max), Detail = Who(r.File) + ". Passou de 1 ms " + (r.Slow == 1 ? "uma vez" : r.Slow + " vezes") + " em " + seconds + " s. " + h, Sev = Rate(r.Max), Locked = true }); }
            l.Insert(0, new Item { Name = max >= 4000 ? "Há atraso suficiente para causar estalos e travadinhas" : max >= 1000 ? "Há picos que podem ser percebidos em som e jogos" : "Os drivers respondem rápido", Detail = "Pior caso: " + Us(max) + ". Até 1 ms não se percebe; acima de 4 ms o som costuma falhar." + (max < 1000 ? " Se o problema vai e volta, repita enquanto ele acontece." : ""), Sev = Rate(max), Locked = true }); return l;
        }
    }

    /// <summary>Velocidade real do disco, sem o cache do Windows, com um arquivo temporário que some no fim.</summary>
    public static class DiskTest
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string f, uint acc, int share, IntPtr sec, int disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(IntPtr h, IntPtr b, int n, out int got, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr h, IntPtr b, int n, out int got, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(IntPtr h, long to, IntPtr now, int how);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr a, IntPtr n, int type, int prot);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr a, IntPtr n, int type);
        const int MB = 1 << 20; static readonly IntPtr Bad = new IntPtr(-1);
        public class Got { public double Read, Write, Iops, Ms; }
        public static volatile List<Bar> Bars = new List<Bar>();

        public static List<Item> Volumes(Action<string> log, CancellationToken ct)
        {
            var d = SystemInfo.Disks(); var l = d.Select(x => new Item { Key = x.Letter, Name = x.Letter + ": " + (x.Label == "" ? "" : x.Label + " · ") + x.Media + (x.Bus == "" ? "" : " " + x.Bus), Detail = x.Model + " · " + x.FreeGb.ToString("0") + " GB livres", Tag = x, Checked = x.System, Locked = x.FreeGb < 3 }).ToList();
            foreach (var x in DriveInfo.GetDrives().Where(q => q.DriveType == DriveType.Removable && q.IsReady)) l.Add(new Item { Key = x.Name.Substring(0, 1), Name = x.Name.Substring(0, 2) + " pendrive ou cartão", Detail = Util.Bytes(x.TotalFreeSpace) + " livres", Tag = new DiskInfo { Letter = x.Name.Substring(0, 1), Media = "Pendrive", Bus = "USB", Model = "" }, Locked = x.TotalFreeSpace < 1L << 30 }); return l;
        }
        static IntPtr Open(string f, bool create) { var h = CreateFileW(f, 0xC0000000 | 0x10000, 7, IntPtr.Zero, create ? 1 : 3, 0x20000000 | 0x80000000 | (create ? 0x04000000u : 0), IntPtr.Zero); if (h == Bad) throw new System.ComponentModel.Win32Exception(); return h; }
        public static Got Test(string root, bool hdd, long size, Action<double> pct, CancellationToken ct)
        {
            string f = Path.Combine(root, "NetGrid-teste-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp"); var g = new Got(); int block = 4 * MB; IntPtr buf = VirtualAlloc(IntPtr.Zero, new IntPtr(block), 0x3000, 4); var main = Open(f, true); // o arquivo se apaga sozinho quando a última referência fecha, mesmo se o programa cair
            try
            {
                var rnd = new byte[block]; new Random(1).NextBytes(rnd); Marshal.Copy(rnd, 0, buf, block); int n; long done = 0; var sw = Stopwatch.StartNew();
                for (; done < size && (sw.Elapsed.TotalSeconds < 12 || done < 64L * MB); done += block) { ct.ThrowIfCancellationRequested(); if (!WriteFile(main, buf, block, out n, IntPtr.Zero) || n != block) throw new System.ComponentModel.Win32Exception(); pct(45.0 * done / size); }
                g.Write = done / 1e6 / sw.Elapsed.TotalSeconds; long len = done; int workers = hdd ? 1 : 4; long total = 0, at = -1; Exception bad = null; sw.Restart();
                var th = Enumerable.Range(0, workers).Select(i => new Thread(() => { IntPtr h = Bad, b = VirtualAlloc(IntPtr.Zero, new IntPtr(block), 0x3000, 4); try { h = Open(f, false); while (!ct.IsCancellationRequested && sw.Elapsed.TotalSeconds < 8) { long k = Interlocked.Increment(ref at); if (k * block >= len) break; int r; SetFilePointerEx(h, k * block, IntPtr.Zero, 0); if (!ReadFile(h, b, block, out r, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception(); Interlocked.Add(ref total, r); pct(45 + 30.0 * k * block / len); } } catch (Exception e) { bad = e; } finally { if (h != Bad) CloseHandle(h); VirtualFree(b, IntPtr.Zero, 0x8000); } })).ToList();
                th.ForEach(x => x.Start()); th.ForEach(x => x.Join()); if (bad != null) throw bad; ct.ThrowIfCancellationRequested(); g.Read = total / 1e6 / sw.Elapsed.TotalSeconds; var q = new Random(7); int c = 0; sw.Restart();
                while (sw.Elapsed.TotalSeconds < 3) { ct.ThrowIfCancellationRequested(); SetFilePointerEx(main, (long)(q.NextDouble() * (len / 4096 - 1)) * 4096, IntPtr.Zero, 0); if (!ReadFile(main, buf, 4096, out n, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception(); c++; if ((c & 63) == 0) pct(75 + 25 * sw.Elapsed.TotalSeconds / 3); } g.Iops = c / sw.Elapsed.TotalSeconds; g.Ms = 1000 / Math.Max(.001, g.Iops); return g;
            }
            finally { CloseHandle(main); VirtualFree(buf, IntPtr.Zero, 0x8000); }
        }
        /// <summary>Leitura, gravação (MB/s) e acessos por segundo que se esperam de cada tipo de disco.</summary>
        public static double[] Expected(DiskInfo d) { return d.Media == "SSD" && d.Bus == "NVMe" ? new[] { 1500.0, 800, 6000 } : d.Media == "SSD" ? new[] { 400.0, 250, 4000 } : d.Media.StartsWith("HD") ? new[] { 90.0, 80, 60 } : new[] { 30.0, 8, 200 }; }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            var bars = new List<Bar>(); Bars = bars; int k = 0; foreach (var i in sel)
            {
                var d = (DiskInfo)i.Tag; int at = k++; log("Testando " + d.Letter + ": (" + d.Media + "). Um arquivo temporário é gravado, lido e apagado."); long size = d.Media == "SSD" ? 1L << 30 : 256L << 20; Got g; try { g = Test(d.Letter + ":\\", d.Media.StartsWith("HD"), size, p => Maintenance.Progress((at * 100 + p) / sel.Count), ct); } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Não foi possível testar " + d.Letter + ": " + e.Message); continue; }
                var x = Expected(d); Func<double, double, Sev> sv = (v, w) => v < w * .4 ? Sev.Warn : Sev.Ok;
                if (new[] { sv(g.Read, x[0]), sv(g.Write, x[1]), sv(g.Iops, x[2]) }.Any(s => s >= Sev.Warn)) { log("Resultado baixo. Aguardando o disco descansar para confirmar."); for (int s = 0; s < 15; s++) { ct.ThrowIfCancellationRequested(); Thread.Sleep(1000); } try { var b = Test(d.Letter + ":\\", d.Media.StartsWith("HD"), size, p => Maintenance.Progress((at * 100 + p) / sel.Count), ct); g = new Got { Read = Math.Max(g.Read, b.Read), Write = Math.Max(g.Write, b.Write), Iops = Math.Max(g.Iops, b.Iops), Ms = Math.Min(g.Ms, b.Ms) }; } catch (OperationCanceledException) { throw; } catch (Exception e) { log("A confirmação falhou: " + e.Message); } } // o cache de gravação cheio ou outro programa derrubam uma medição isolada Action<string, double, double, string> add = (n, v, w, u) => bars.Add(new Bar { Name = d.Letter + ": " + n, Value = Math.Min(100, 50 * v / w), Text = v.ToString("N0") + " " + u, Sub = "esperado: " + w.ToString("N0") + " ou mais", Sev = sv(v, w) }); add("leitura", g.Read, x[0], "MB/s"); add("gravação", g.Write, x[1], "MB/s"); add("arquivos pequenos", g.Iops, x[2], "acessos/s"); Bars = bars.ToList();
                bool low = new[] { sv(g.Read, x[0]), sv(g.Write, x[1]), sv(g.Iops, x[2]) }.Any(s => s >= Sev.Warn); log(string.Format("{0}: leitura {1:N0} MB/s, gravação {2:N0} MB/s, resposta {3:0.00} ms.", d.Letter, g.Read, g.Write, g.Ms)); log(low ? "Bem abaixo do normal para este tipo de disco. Causas comuns: disco quase cheio, em uso durante o teste, superaquecido ou com defeito. Confira “Saúde dos discos”." : d.Media.StartsWith("HD") ? "Normal para um HD. Trocar por um SSD é o que mais acelera este computador." : "Dentro do esperado.");
            }
        }
    }
}
