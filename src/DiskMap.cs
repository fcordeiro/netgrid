using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace NetGrid
{
    /// <summary>
    /// Mapa real do disco, só leitura: o bitmap do volume diz o que está ocupado e a MFT do NTFS diz onde fica cada
    /// pedaço de cada arquivo. Precisa de administrador.
    /// </summary>
    public static class DiskMap
    {
        public const int Cells = 72 * 14;
        public class Result { public double[] Used = new double[Cells], Frag = new double[Cells]; public string Summary; public long Files, FragFiles; public bool Ntfs; public double FreePct; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint acc, int share, IntPtr sa, int disp, int flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref long i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(SafeFileHandle h, long p, IntPtr n, int m);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int r, IntPtr ov);

        public static Result Read(string letter, CancellationToken ct)
        {
            using (var h = CreateFile(@"\\.\" + letter + ":", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new Win32Exception(); var r = new Result(); long total = Bitmap(h, r, ct); int got; var v = new byte[128];
                if (DeviceIoControl(h, 0x90064, IntPtr.Zero, 0, v, v.Length, out got, IntPtr.Zero)) { r.Ntfs = true; Mft(h, v, total, r, ct); }
                double fp = r.Files == 0 ? 0 : 100.0 * r.FragFiles / r.Files;
                r.Summary = "Disco " + letter + ": " + r.FreePct.ToString("0") + "% livre." + (r.Ntfs ? " " + r.FragFiles.ToString("N0") + " de " + r.Files.ToString("N0") + " arquivos estão em pedaços (" + fp.ToString("0.0") + "%). Um arquivo grande ocupa vários blocos, por isso o laranja pode dominar o mapa. Em SSD, isso não deixa o computador lento." : " Este sistema de arquivos não informa os pedaços."); return r;
            }
        }
        static void Spread(double[] acc, long lcn, long len, double per) { long end = lcn + len; int c = (int)Math.Min(Cells - 1, lcn / per); while (lcn < end && c < Cells) { long lim = c == Cells - 1 ? end : Math.Min(end, (long)Math.Ceiling((c + 1) * per)); if (lim > lcn) { acc[c] += lim - lcn; lcn = lim; } c++; } }

        static long Bitmap(SafeFileHandle h, Result r, CancellationToken ct)
        {
            long pos = 0, total = 0, used = 0; var o = new byte[16 + (1 << 20)]; double per = 1;
            while (true)
            {
                ct.ThrowIfCancellationRequested(); int got; long ask = pos; bool ok = DeviceIoControl(h, 0x9006F, ref ask, 8, o, o.Length, out got, IntPtr.Zero); int e = Marshal.GetLastWin32Error(); if (!ok && e != 234) throw new Win32Exception(e);
                long start = BitConverter.ToInt64(o, 0), left = BitConverter.ToInt64(o, 8); if (total == 0) { total = start + left; per = Math.Max(1, (double)total / Cells); } long n = Math.Min(left, (got - 16) * 8L), run = -1;
                for (long i = 0; i <= n; i++) { bool on = i < n && (o[16 + (i >> 3)] >> (int)(i & 7) & 1) != 0; if (on && run < 0) run = i; else if (!on && run >= 0) { Spread(r.Used, start + run, i - run, per); used += i - run; run = -1; } }
                pos = start + n; if (ok || n <= 0) break;
            }
            for (int i = 0; i < Cells; i++) r.Used[i] = Math.Min(1, r.Used[i] / per); r.FreePct = total == 0 ? 0 : 100.0 * (total - used) / total; return total;
        }

        struct Ext { public long Lcn, Len; }
        /// <summary>Decodifica a lista de trechos do NTFS, unindo os contíguos. Trechos esparsos não ocupam disco e são ignorados.</summary>
        static void Runs(byte[] b, int p, int end, List<Ext> l)
        {
            long lcn = 0; while (p < end && b[p] != 0)
            {
                int ln = b[p] & 15, on = b[p] >> 4; p++; if (ln == 0 || ln > 8 || on > 8 || p + ln + on > end) return; long len = 0, off = 0; for (int i = 0; i < ln; i++) len |= (long)b[p + i] << 8 * i; p += ln; for (int i = 0; i < on; i++) off |= (long)b[p + i] << 8 * i; if (on > 0 && on < 8 && (b[p + on - 1] & 0x80) != 0) off |= -1L << 8 * on; p += on;
                if (on == 0) continue; lcn += off; if (len <= 0 || lcn < 0) return; if (l.Count > 0 && l[l.Count - 1].Lcn + l[l.Count - 1].Len == lcn) { var z = l[l.Count - 1]; z.Len += len; l[l.Count - 1] = z; } else l.Add(new Ext { Lcn = lcn, Len = len });
            }
        }
        static bool Fix(byte[] b, int o, int size, int sector)
        {
            if (BitConverter.ToUInt32(b, o) != 0x454C4946) return false; int u = BitConverter.ToUInt16(b, o + 4), n = BitConverter.ToUInt16(b, o + 6); if (n < 2 || u + n * 2 > size || (n - 1) * sector > size) return false;
            for (int i = 1; i < n; i++) { int e = o + i * sector - 2; if (b[e] != b[o + u] || b[e + 1] != b[o + u + 1]) return false; b[e] = b[o + u + 2 * i]; b[e + 1] = b[o + u + 2 * i + 1]; } return true;
        }
        static void Attrs(byte[] b, int o, int size, List<Ext> l)
        {
            int p = o + BitConverter.ToUInt16(b, o + 0x14), end = o + size;
            while (p + 24 <= end) { uint type = BitConverter.ToUInt32(b, p); if (type == 0xFFFFFFFF) return; int len = BitConverter.ToInt32(b, p + 4); if (len < 24 || p + len > end) return; if (type == 0x80 && b[p + 8] != 0 && len >= 0x40) Runs(b, p + BitConverter.ToUInt16(b, p + 0x20), p + len, l); p += len; }
        }
        static void Mft(SafeFileHandle h, byte[] v, long total, Result r, CancellationToken ct)
        {
            int sector = BitConverter.ToInt32(v, 40), clus = BitConverter.ToInt32(v, 44), rec = BitConverter.ToInt32(v, 48); long valid = BitConverter.ToInt64(v, 56), mft = BitConverter.ToInt64(v, 64); double per = Math.Max(1, (double)total / Cells); int got;
            if (sector <= 0 || clus <= 0 || rec < 512) return; int first = Math.Max(rec, sector); var one = new byte[Math.Max(first, clus)]; if (!SetFilePointerEx(h, mft * clus, IntPtr.Zero, 0) || !ReadFile(h, one, one.Length, out got, IntPtr.Zero) || !Fix(one, 0, rec, 512)) return;
            var where = new List<Ext>(); Attrs(one, 0, rec, where); int chunk = Math.Max(1 << 22, clus); chunk -= chunk % Math.Max(clus, rec); var gate = new object(); var ext = new HashSet<long>(); long left = valid; var buf = new byte[chunk];
            foreach (var x in where)
            {
                long at = x.Lcn * clus, size = Math.Min(left, x.Len * clus); left -= size;
                for (long done = 0; done < size; done += chunk)
                {
                    ct.ThrowIfCancellationRequested(); int want = (int)Math.Min(chunk, size - done); want += (sector - want % sector) % sector; if (!SetFilePointerEx(h, at + done, IntPtr.Zero, 0) || !ReadFile(h, buf, want, out got, IntPtr.Zero)) return; int n = got / rec, parts = 8;
                    Parallel.For(0, parts, new ParallelOptions { MaxDegreeOfParallelism = 4 }, k =>
                    {
                        var frag = new double[Cells]; long files = 0, ff = 0; var l = new List<Ext>(); var ex = new List<long>();
                        for (int i = n * k / parts; i < n * (k + 1) / parts; i++) { int o = i * rec; if ((BitConverter.ToUInt16(buf, o + 0x16) & 1) == 0 || !Fix(buf, o, rec, 512)) continue; l.Clear(); Attrs(buf, o, rec, l); if (l.Count == 0) continue; long bas = BitConverter.ToInt64(buf, o + 0x20) & 0xFFFFFFFFFFFF; if (bas == 0) files++; if (l.Count < 2 && bas == 0) continue; if (bas != 0) ex.Add(bas); else ff++; foreach (var e in l) Spread(frag, e.Lcn, e.Len, per); }
                        lock (gate) { r.Files += files; r.FragFiles += ff; foreach (var e in ex) ext.Add(e); for (int c = 0; c < Cells; c++) r.Frag[c] += frag[c]; }
                    });
                }
            }
            for (int i = 0; i < Cells; i++) { double u = r.Used[i] * per; r.Frag[i] = u < 1 ? 0 : Math.Min(1, r.Frag[i] / u); }
        }
    }

    /// <summary>Soma o que ocupa o disco por categoria. Só lê nomes e tamanhos.</summary>
    public static class DiskUse
    {
        static readonly string[] Games = { @"\steamapps\", @"\Epic Games\", @"\Riot Games\", @"\XboxGames\", @"\Battle.net\", @"\Ubisoft\", @"\EA Games\", @"\GOG Games\", @"\GOG Galaxy\Games\", @"\Rockstar Games\", @"\Roblox\" };
        static string Kind(string p)
        {
            string s = p.Substring(2); foreach (var g in Games) if (s.IndexOf(g, StringComparison.OrdinalIgnoreCase) >= 0) return "Jogos"; Func<string, bool> at = x => s.StartsWith(x, StringComparison.OrdinalIgnoreCase);
            if (at(@"\Windows\") || at(@"\Windows.old\")) return "Windows"; if (at(@"\Program Files") || at(@"\ProgramData\")) return "Programas"; if (at(@"\$Recycle.Bin\")) return "Lixeira"; if (at(@"\pagefile.sys") || at(@"\hiberfil.sys") || at(@"\swapfile.sys")) return "Memória virtual e hibernação";
            if (at(@"\Users\")) { var q = s.Split('\\'); string f = q.Length > 4 ? (q[3].StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) && q.Length > 5 ? q[4] : q[3]).ToLowerInvariant() : ""; switch (f) { case "appdata": return "Dados dos programas"; case "downloads": return "Downloads"; case "pictures": case "imagens": case "videos": case "vídeos": case "music": case "músicas": return "Fotos, vídeos e músicas"; case "documents": case "documentos": case "desktop": case "área de trabalho": return "Documentos e Área de Trabalho"; default: return "Outros arquivos pessoais"; } }
            return "Outras pastas";
        }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            var sum = new Dictionary<string, long>(); var top = new List<Tuple<long, string>>(); long used = 0, free = 0, seen = 0, denied = 0; var gate = new object(); var tick = System.Diagnostics.Stopwatch.StartNew();
            Func<List<Slice>> slices = () => sum.OrderByDescending(x => x.Value).Select(x => new Slice { Name = x.Key, Value = x.Value }).ToList();
            foreach (var i in sel) { var d = new DriveInfo(i.Key); used += d.TotalSize - d.TotalFreeSpace; free += d.TotalFreeSpace; }
            foreach (var i in sel)
            {
                bool ssd = i.Tag is DiskInfo && ((DiskInfo)i.Tag).Media == "SSD"; log("Lendo o disco " + i.Key + ":"); var work = new System.Collections.Concurrent.BlockingCollection<string>(new System.Collections.Concurrent.ConcurrentStack<string>()); int pend = 1; work.Add(i.Key + @":\");
                Action body = () =>
                {
                    foreach (var dir in work.GetConsumingEnumerable(ct))
                    {
                        try
                        {
                            var loc = new Dictionary<string, long>(); long n = 0; var big = new List<Tuple<long, string>>();
                            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                            {
                                if ((e.Attributes & FileAttributes.Directory) != 0) { if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && !IsCloud(e.Attributes)) continue; if (e.FullName.EndsWith(@"\Windows\WinSxS", StringComparison.OrdinalIgnoreCase)) continue; Interlocked.Increment(ref pend); work.Add(e.FullName); continue; }
                                if (((int)e.Attributes & 0x441000) != 0) continue; long z = ((FileInfo)e).Length; n += z; string k = Kind(e.FullName); long v; loc.TryGetValue(k, out v); loc[k] = v + z; if (z > 200L << 20) big.Add(Tuple.Create(z, e.FullName));
                            }
                            lock (gate) { seen += n; foreach (var x in loc) { long v; sum.TryGetValue(x.Key, out v); sum[x.Key] = v + x.Value; } top.AddRange(big); if (tick.ElapsedMilliseconds > 350) { tick.Restart(); Maintenance.Show(slices(), Util.Bytes(seen), "encontrados até agora"); Maintenance.Progress(Math.Min(99, 100.0 * seen / Math.Max(1, used))); } }
                        }
                        catch (OperationCanceledException) { throw; } catch { Interlocked.Increment(ref denied); }
                        finally { if (Interlocked.Decrement(ref pend) == 0) work.CompleteAdding(); }
                    }
                };
                try { Task.WaitAll(Enumerable.Range(0, ssd ? 6 : 1).Select(_ => Task.Factory.StartNew(body, TaskCreationOptions.LongRunning)).ToArray()); } catch (AggregateException) { ct.ThrowIfCancellationRequested(); throw; }
            }
            // O que não pôde ser lido e os componentes compartilhados do Windows aparecem como diferença, para a soma fechar com o disco.
            if (used - seen > used / 200) sum["Sistema e áreas reservadas"] = used - seen; var res = slices(); res.Add(new Slice { Name = "Livre", Value = free, Tint = Donut.Free }); Maintenance.Show(res, Util.Bytes(used), "em uso de " + Util.Bytes(used + free)); Maintenance.Progress(100);
            if (top.Count > 0) { log("Maiores arquivos:"); foreach (var x in top.OrderByDescending(x => x.Item1).Take(15)) log("  " + Util.Bytes(x.Item1).PadLeft(9) + "  " + x.Item2); } if (denied > 0) log(denied + " pastas protegidas não puderam ser lidas.");
        }
        static bool IsCloud(FileAttributes a) { return ((int)a & 0x440000) != 0; }
    }
}
