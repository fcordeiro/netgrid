using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace NetGrid
{
    /// <summary>Volume aberto só para leitura, com leitura em qualquer posição e um pequeno cache.</summary>
    public sealed class Volume : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint acc, int share, IntPtr sa, int disp, int flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref long i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(SafeFileHandle h, long p, IntPtr n, int m);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int r, IntPtr ov);

        const int Block = 1 << 18; readonly SafeFileHandle h; readonly Dictionary<long, byte[]> cache = new Dictionary<long, byte[]>(); readonly Queue<long> order = new Queue<long>();
        public readonly long Length; public long BadBlocks;
        public Volume(string letter)
        {
            h = CreateFile(@"\\.\" + letter + ":", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h.IsInvalid) throw new Win32Exception();
            int got; DeviceIoControl(h, 0x90083, IntPtr.Zero, 0, null, 0, out got, IntPtr.Zero); var o = new byte[8]; if (!DeviceIoControl(h, 0x7405C, IntPtr.Zero, 0, o, 8, out got, IntPtr.Zero)) throw new Win32Exception(); Length = BitConverter.ToInt64(o, 0);
        }
        byte[] Get(long i)
        {
            byte[] b; if (cache.TryGetValue(i, out b)) return b; int want = (int)Math.Min(Block, Length - i * Block), got; b = new byte[want];
            if (!SetFilePointerEx(h, i * Block, IntPtr.Zero, 0) || !ReadFile(h, b, want, out got, IntPtr.Zero))
            {
                // Setor com defeito: lê o que der, em pedaços, e deixa zeros no resto.
                BadBlocks++; b = new byte[want]; var s = new byte[4096]; for (int p = 0; p < want; p += 4096) { int n = Math.Min(4096, want - p); if (SetFilePointerEx(h, i * Block + p, IntPtr.Zero, 0) && ReadFile(h, s, n, out got, IntPtr.Zero)) Buffer.BlockCopy(s, 0, b, p, got); }
            }
            if (order.Count >= 48) cache.Remove(order.Dequeue()); cache[i] = b; order.Enqueue(i); return b;
        }
        public int Read(long at, byte[] buf, int off, int n)
        {
            int done = 0; while (done < n && at >= 0 && at < Length) { long i = at / Block; var b = Get(i); int o = (int)(at - i * Block), k = Math.Min(n - done, b.Length - o); if (k <= 0) break; Buffer.BlockCopy(b, o, buf, off + done, k); done += k; at += k; } return done;
        }
        public byte[] Bytes(long at, int n) { var b = new byte[n]; Read(at, b, 0, n); return b; }
        /// <summary>Mapa do que está ocupado, em clusters. Null quando o Windows não reconhece o sistema de arquivos.</summary>
        public System.Collections.BitArray Used()
        {
            var o = new byte[16 + (1 << 20)]; long pos = 0; System.Collections.BitArray r = null;
            while (true)
            {
                long ask = pos; int got; bool ok = DeviceIoControl(h, 0x9006F, ref ask, 8, o, o.Length, out got, IntPtr.Zero); if (!ok && Marshal.GetLastWin32Error() != 234) return null;
                long start = BitConverter.ToInt64(o, 0), left = BitConverter.ToInt64(o, 8), n = Math.Min(left, (got - 16) * 8L); if (r == null) { if (start + left > int.MaxValue) return null; r = new System.Collections.BitArray((int)(start + left)); }
                for (long i = 0; i < n; i++) if ((o[16 + (i >> 3)] >> (int)(i & 7) & 1) != 0) r[(int)(start + i)] = true; pos = start + n; if (ok || n <= 0) return r;
            }
        }
        public byte[] NtfsData() { int got; var v = new byte[128]; return DeviceIoControl(h, 0x90064, IntPtr.Zero, 0, v, v.Length, out got, IntPtr.Zero) ? v : null; }
        public void Dispose() { h.Dispose(); }
    }

    /// <summary>Arquivo apagado que ainda pode ser lido. Trechos em bytes do volume; posição −1 é um trecho de zeros.</summary>
    public class Lost { public string Name, Path = ""; public long Size; public List<KeyValuePair<long, long>> Parts = new List<KeyValuePair<long, long>>(); public byte[] Inline; public double Damaged; public bool Empty; public DateTime When; }

    /// <summary>
    /// Recuperação só de leitura: o disco de origem nunca é alterado. A busca rápida lê os registros de arquivos apagados
    /// (NTFS, FAT e exFAT); a profunda procura o conteúdo pelo formato e serve até para pendrive corrompido ou formatado.
    /// </summary>
    public static class Recover
    {
        public static string Source, Dest, Filter = ""; public static bool Deep; static string scanned;

        // ---------- tipos ----------
        static readonly string[][] Kinds = {
            new[] { "Fotos", ".jpg .jpeg .png .gif .bmp .heic .webp .tif .tiff .raw .cr2 .cr3 .nef .arw .dng .psd .svg" },
            new[] { "Vídeos", ".mp4 .mov .avi .mkv .wmv .3gp .mts .m2ts .webm .mpg .mpeg" },
            new[] { "Músicas e gravações", ".mp3 .wav .flac .m4a .ogg .opus .wma .aac" },
            new[] { "Documentos", ".pdf .doc .docx .xls .xlsx .ppt .pptx .odt .ods .odp .txt .rtf .csv .pst .ost .eml .msg .mdb .accdb .pub .one .xml .epub" },
            new[] { "Projetos", ".dwg .dxf .skp .blend .step .stp .stl .3mf .cdr .ai .indd .prproj .aep .f3d .sldprt .kdbx .pfx .p12" },
            new[] { "Compactados", ".zip .rar .7z .iso .tar .gz" } };
        public static string Kind(string name) { string e; try { e = Path.GetExtension(name).ToLowerInvariant(); } catch { return "Outros"; } if (e != "") foreach (var k in Kinds) if ((" " + k[1] + " ").Contains(" " + e + " ")) return k[0]; return "Outros"; }
        static bool Zero(byte[] b, int n) { for (int i = 0; i < n; i++) if (b[i] != 0) return false; return true; }
        static uint U32(byte[] b, int o) { return BitConverter.ToUInt32(b, o); } static ushort U16(byte[] b, int o) { return BitConverter.ToUInt16(b, o); } static long I64(byte[] b, int o) { return BitConverter.ToInt64(b, o); }
        static long Be32(byte[] b, int o) { return (long)b[o] << 24 | (long)b[o + 1] << 16 | (long)b[o + 2] << 8 | b[o + 3]; }

        /// <summary>O início do arquivo combina com a extensão? Null quando o tipo não tem assinatura conhecida.</summary>
        static bool? Match(string name, byte[] b)
        {
            string e; try { e = Path.GetExtension(name).ToLowerInvariant(); } catch { return null; } Func<string, int, bool> at = (s, o) => { for (int i = 0; i < s.Length; i++) if (b[o + i] != s[i]) return false; return true; };
            switch (e)
            {
                case ".jpg": case ".jpeg": return b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF; case ".png": return at("\u0089PNG", 0); case ".gif": return at("GIF8", 0); case ".bmp": return at("BM", 0); case ".pdf": return at("%PDF", 0);
                case ".zip": case ".docx": case ".xlsx": case ".pptx": case ".odt": case ".ods": case ".3mf": case ".epub": return at("PK", 0) && b[2] < 9; case ".doc": case ".xls": case ".ppt": case ".msg": return b[0] == 0xD0 && b[1] == 0xCF; case ".rar": return at("Rar!", 0); case ".7z": return at("7z", 0);
                case ".mp4": case ".mov": case ".m4a": case ".heic": case ".3gp": return at("ftyp", 4) || at("moov", 4) || at("mdat", 4) || at("wide", 4); case ".wav": case ".avi": case ".webp": return at("RIFF", 0); case ".mkv": case ".webm": return b[0] == 0x1A && b[1] == 0x45; case ".flac": return at("fLaC", 0); case ".ogg": case ".opus": return at("OggS", 0); case ".mp3": return at("ID3", 0) || b[0] == 0xFF && (b[1] & 0xE0) == 0xE0; default: return null;
            }
        }
        static byte[] Head(Volume v, Lost f) { if (f.Inline != null) { var b = new byte[Math.Max(64, f.Inline.Length)]; Buffer.BlockCopy(f.Inline, 0, b, 0, f.Inline.Length); return b; } var p = f.Parts.FirstOrDefault(x => x.Key >= 0); return p.Value == 0 ? new byte[64] : v.Bytes(p.Key, 512); }

        // ---------- NTFS ----------
        class Rec { public string Name; public long Parent; public int Seq, ParentSeq; }
        static bool Fix(byte[] b, int o, int size)
        {
            if (U32(b, o) != 0x454C4946) return false; int u = U16(b, o + 4), n = U16(b, o + 6); if (n < 2 || u + n * 2 > size || (n - 1) * 512 > size) return false;
            for (int i = 1; i < n; i++) { int e = o + i * 512 - 2; if (b[e] != b[o + u] || b[e + 1] != b[o + u + 1]) return false; b[e] = b[o + u + 2 * i]; b[e + 1] = b[o + u + 2 * i + 1]; } return true;
        }
        /// <summary>Trechos do NTFS em clusters. Lcn −1 = esparso.</summary>
        static bool Runs(byte[] b, int p, int end, List<KeyValuePair<long, long>> l)
        {
            long lcn = 0; while (p < end && b[p] != 0)
            {
                int ln = b[p] & 15, on = b[p] >> 4; p++; if (ln == 0 || ln > 8 || on > 8 || p + ln + on > end) return false; long len = 0, off = 0; for (int i = 0; i < ln; i++) len |= (long)b[p + i] << 8 * i; p += ln; for (int i = 0; i < on; i++) off |= (long)b[p + i] << 8 * i; if (on > 0 && on < 8 && (b[p + on - 1] & 0x80) != 0) off |= -1L << 8 * on; p += on;
                if (len <= 0) return false; if (on == 0) { l.Add(new KeyValuePair<long, long>(-1, len)); continue; } lcn += off; if (lcn < 0) return false; l.Add(new KeyValuePair<long, long>(lcn, len));
            }
            return true;
        }
        static List<Lost> Ntfs(Volume v, Action<string> log, CancellationToken ct)
        {
            var d = v.NtfsData(); if (d == null) return new List<Lost>(); int clus = BitConverter.ToInt32(d, 44), rec = BitConverter.ToInt32(d, 48); long valid = I64(d, 56), mft = I64(d, 64); var used = v.Used(); if (clus <= 0 || rec < 512 || used == null) return new List<Lost>();
            var one = v.Bytes(mft * clus, rec); var where = new List<KeyValuePair<long, long>>(); if (!Fix(one, 0, rec)) return new List<Lost>();
            for (int p = U16(one, 0x14); p + 24 < rec && U32(one, p) != 0xFFFFFFFF;) { int len = (int)U32(one, p + 4); if (len < 24) break; if (U32(one, p) == 0x80 && one[p + 8] != 0) Runs(one, p + U16(one, p + 0x20), p + len, where); p += len; }
            var dirs = new Dictionary<long, Rec>(); var found = new List<KeyValuePair<Lost, Rec>>(); long idx = 0, total = valid / rec, left = valid; int per = Math.Max(1, (1 << 22) / rec);
            foreach (var r in where)
            {
                for (long at = r.Key * clus, end = at + Math.Min(left, r.Value * clus); at + rec <= end;)
                {
                    ct.ThrowIfCancellationRequested(); int n = (int)Math.Min(per, (end - at) / rec); var b = v.Bytes(at, n * rec); at += (long)n * rec; left -= (long)n * rec;
                    for (int i = 0; i < n; i++, idx++)
                    {
                        int o = i * rec; int flags = U16(b, o + 0x16); bool live = (flags & 1) != 0, dir = (flags & 2) != 0; if (live && !dir || !Fix(b, o, rec) || (I64(b, o + 0x20) & 0xFFFFFFFFFFFF) != 0) continue;
                        string name = null; long parent = 0; int pseq = 0, space = 9; var f = new Lost(); bool data = false, bad = false, listed = false;
                        for (int p = o + U16(b, o + 0x14); p + 24 <= o + rec;)
                        {
                            uint type = U32(b, p); if (type == 0xFFFFFFFF) break; int len = (int)U32(b, p + 4); if (len < 24 || p + len > o + rec) break; bool res = b[p + 8] == 0; int c = p + U16(b, p + 0x14);
                            if (type == 0x30 && res && c + 66 <= p + len) { int nl = b[c + 64], ns = b[c + 65]; if (c + 66 + nl * 2 <= p + len && (name == null || ns != 2 && space == 2)) { name = Encoding.Unicode.GetString(b, c + 66, nl * 2); space = ns; long pr = I64(b, c); parent = pr & 0xFFFFFFFFFFFF; pseq = (int)(pr >> 48 & 0xFFFF); try { f.When = DateTime.FromFileTimeUtc(I64(b, c + 16)); } catch { } } }
                            else if (type == 0x20) listed = true;
                            else if (type == 0x80 && b[p + 9] == 0 && !data)
                            {
                                data = true; if ((U16(b, p + 12) & 0x40FF) != 0) bad = true; // comprimido ou criptografado
                                if (res) { int sz = (int)U32(b, p + 16); if (sz < 0 || c + sz > p + len) bad = true; else { f.Size = sz; f.Inline = new byte[sz]; Buffer.BlockCopy(b, c, f.Inline, 0, sz); } }
                                else { f.Size = I64(b, p + 0x30); if (I64(b, p + 0x10) != 0 || !Runs(b, p + U16(b, p + 0x20), p + len, f.Parts)) bad = true; }
                            }
                            p += len;
                        }
                        if (name == null) continue; var rc = new Rec { Name = name, Parent = parent, Seq = U16(b, o + 0x10), ParentSeq = pseq }; if (dir) { dirs[idx] = rc; continue; } if (live || !data || bad || f.Size <= 0 || listed && f.Parts.Count == 0 && f.Inline == null) continue;
                        long cl = 0, hit = 0, cap = 0; foreach (var x in f.Parts) { cap += x.Value; if (x.Key < 0) continue; for (long k = x.Key; k < x.Key + x.Value; k++) { cl++; if (k >= used.Length || used[(int)k]) hit++; } } if (f.Inline == null && (cap * clus < f.Size || cl == 0)) continue;
                        f.Damaged = cl == 0 ? 0 : (double)hit / cl; f.Name = name; f.Parts = f.Parts.Select(x => new KeyValuePair<long, long>(x.Key < 0 ? -1 : x.Key * clus, x.Value * clus)).ToList(); found.Add(new KeyValuePair<Lost, Rec>(f, rc));
                    }
                    Maintenance.Progress(80.0 * idx / Math.Max(1, total));
                }
            }
            foreach (var x in found)
            {
                var parts = new List<string>(); long p = x.Value.Parent; int sq = x.Value.ParentSeq; Rec q;
                // Ao apagar uma pasta, o NTFS soma 1 ao número de sequência dela; fora disso, o registro já é de outra pasta.
                for (int i = 0; i < 40 && p != 5; i++) { if (!dirs.TryGetValue(p, out q) || q.Seq != sq && q.Seq != (sq + 1 & 0xFFFF)) { parts.Add("Pasta desconhecida"); break; } parts.Add(q.Name); p = q.Parent; sq = q.ParentSeq; }
                parts.Reverse(); x.Key.Path = string.Join("\\", parts);
            }
            return found.Select(x => x.Key).ToList();
        }

        // ---------- FAT e exFAT ----------
        class Fs { public Volume V; public int Clus, Bits; public long Data, FatAt, Count; public byte[] Fat; public System.Collections.BitArray Ex; public List<Lost> Out = new List<Lost>(); public HashSet<long> Seen = new HashSet<long>(); public CancellationToken Ct;
            public long At(long c) { return Data + (c - 2) * Clus; }
            public long Next(long c) { if (c < 2 || c >= Count + 2) return 0; if (Bits == 16) return (c + 1) * 2 > Fat.Length ? 0 : U16(Fat, (int)c * 2); if ((c + 1) * 4 > Fat.Length) return 0; uint n = U32(Fat, (int)c * 4); return Bits == 32 ? n & 0x0FFFFFFF : n; }
            public bool Used(long c) { if (c < 2 || c >= Count + 2) return true; return Ex != null ? Ex[(int)c - 2] : Next(c) != 0; }
            public byte[] Chain(long c, long max) { var m = new MemoryStream(); long lim = Bits == 16 ? 0xFFF0 : Bits == 32 ? 0x0FFFFFF0 : 0xFFFFFFF0; for (int i = 0; c >= 2 && c < Math.Min(lim, Count + 2) && m.Length < max && i < 200000; i++) { m.Write(V.Bytes(At(c), Clus), 0, Clus); c = Next(c); } return m.ToArray(); }
        }
        /// <summary>A lista de trechos se perde ao apagar em FAT. Os clusters livres seguintes ao primeiro são a melhor aposta, e a certa quando o arquivo não estava fragmentado.</summary>
        static void Follow(Fs s, Lost f, long c) { long need = (f.Size + s.Clus - 1) / s.Clus, run = -1, len = 0; for (; need > 0 && c < s.Count + 2; c++) { if (s.Used(c)) { if (len > 0) { f.Parts.Add(new KeyValuePair<long, long>(s.At(run), len * s.Clus)); len = 0; } continue; } if (len == 0) run = c; len++; need--; } if (len > 0) f.Parts.Add(new KeyValuePair<long, long>(s.At(run), len * s.Clus)); }

        static List<Lost> Fat(Volume v, byte[] b, CancellationToken ct)
        {
            int bps = U16(b, 11), spc = b[13], nf = b[16]; if (bps < 512 || bps > 4096 || spc == 0 || nf == 0) return new List<Lost>(); long tot = U16(b, 19) != 0 ? U16(b, 19) : U32(b, 32), fsz = U16(b, 22) != 0 ? U16(b, 22) : U32(b, 36), root = U16(b, 17) * 32; long res = U16(b, 14), dataSec = res + nf * fsz + (root + bps - 1) / bps;
            var s = new Fs { V = v, Clus = bps * spc, Data = dataSec * bps, FatAt = res * bps, Count = (tot - dataSec) / spc, Ct = ct }; if (s.Count < 4085) return new List<Lost>(); s.Bits = s.Count < 65525 ? 16 : 32; if (fsz * bps > 1 << 30) return new List<Lost>(); s.Fat = v.Bytes(s.FatAt, (int)(fsz * bps));
            var dir = s.Bits == 16 ? v.Bytes((res + nf * fsz) * bps, (int)root) : s.Chain(U32(b, 44), 1 << 26); FatDir(s, dir, "", false, 0, 0); return s.Out;
        }
        static void FatDir(Fs s, byte[] d, string path, bool gone, int depth, long hi)
        {
            var lfn = new List<string>(); bool lfnDel = false;
            for (int o = 0; o + 32 <= d.Length; o += 32)
            {
                s.Ct.ThrowIfCancellationRequested(); byte first = d[o]; if (first == 0) { if (gone) break; if (Zero(d.Skip(o).Take(32).ToArray(), 32)) break; } int at = d[o + 11]; bool del = first == 0xE5;
                if (at == 0x0F) { if (lfn.Count > 0 && lfnDel != del) lfn.Clear(); lfnDel = del; var q = new StringBuilder(); foreach (var r in new[] { new[] { 1, 5 }, new[] { 14, 6 }, new[] { 28, 2 } }) for (int i = 0; i < r[1]; i++) { char c = (char)U16(d, o + r[0] + i * 2); if (c == 0 || c == 0xFFFF) break; q.Append(c); } lfn.Insert(0, q.ToString()); continue; }
                string nm = Encoding.GetEncoding(850).GetString(d, o, 8).TrimEnd(), ex = Encoding.GetEncoding(850).GetString(d, o + 8, 3).TrimEnd(); if (del && nm.Length > 0) nm = "_" + nm.Substring(1); string name = lfn.Count > 0 && lfnDel == del ? string.Concat(lfn) : nm + (ex == "" ? "" : "." + ex); lfn.Clear();
                if ((at & 8) != 0 || first == (byte)'.' || (at & 0xC0) != 0 || name.Any(c => c < 32)) continue; long low = U16(d, o + 26), c0 = (long)U16(d, o + 20) << 16 | low, size = U32(d, o + 28); bool isDir = (at & 0x10) != 0, dead = gone || del;
                if (isDir)
                {
                    if (depth > 30) continue; if (dead && s.Bits == 32 && c0 >> 16 == 0) c0 = Guess(s, c0, x => x[0] == '.' && x[1] == ' ' && x[32] == '.' && x[33] == '.' && U16(x, 26) == (ushort)low); if (c0 < 2 || c0 >= s.Count + 2 || !s.Seen.Add(c0)) continue;
                    var sub = dead ? s.V.Bytes(s.At(c0), s.Clus) : s.Chain(c0, 1 << 26); if (sub.Length < 64 || sub[0] != '.' || sub[32] != '.' || sub[33] != '.') continue; FatDir(s, sub, path == "" ? name : path + "\\" + name, dead, depth + 1, c0 >> 16); continue;
                }
                if (!dead || size == 0 || low == 0 && c0 == 0) continue;
                // O Windows zera a metade alta do primeiro cluster ao apagar: ela é achada pela assinatura do arquivo.
                var f = new Lost { Name = name, Path = path, Size = size }; if (s.Bits == 32 && c0 >> 16 == 0 && s.Count > 65536) { var probe = s.V.Bytes(s.At(c0), 512); bool? hit = Match(name, probe); if (s.Used(c0) || hit == false || hit == null && !Plausible(s, c0, size)) { long g = Guess(s, low, x => Match(name, x) == true); if (g == 0) { g = hi << 16 | low; if (hi == 0 || s.Used(g) || !Plausible(s, g, size)) { g = 0; for (long h = 0; h <= s.Count >> 16 && g == 0; h++) { long c = h << 16 | low; if (c >= 2 && c < s.Count + 2 && !s.Used(c) && Plausible(s, c, size)) g = c; } } if (g > 0) f.Damaged = .5; } if (g > 0) c0 = g; } }
                try { int dt = U16(d, o + 24), tm = U16(d, o + 22); f.When = new DateTime(1980 + (dt >> 9), dt >> 5 & 15, dt & 31, tm >> 11, tm >> 5 & 63, Math.Min(59, (tm & 31) * 2), DateTimeKind.Local).ToUniversalTime(); } catch { }
                if (s.Used(c0)) f.Damaged = 1; else Follow(s, f, c0); if (f.Parts.Sum(x => x.Value) < f.Size) { if (f.Damaged < 1) f.Damaged = .5; if (f.Parts.Count == 0) continue; } s.Out.Add(f);
            }
        }
        /// <summary>Sem assinatura para conferir: o começo tem dados e o que sobra do último setor está zerado, como o Windows grava.</summary>
        static bool Plausible(Fs s, long c, long size) { if (Zero(s.V.Bytes(s.At(c), 512), (int)Math.Min(512, size))) return false; int left = (int)(size % 512); if (left == 0) return true; var e = s.V.Bytes(s.At(c) + (size - 1) / 512 * 512, 512); return e.Length == 512 && e.Skip(left).All(x => x == 0); }
        static long Guess(Fs s, long low, Func<byte[], bool> ok) { for (long h = 0; h <= s.Count >> 16; h++) { long c = h << 16 | (low & 0xFFFF); if (c < 2 || c >= s.Count + 2 || s.Used(c)) continue; if (ok(s.V.Bytes(s.At(c), 512))) return c; } return 0; }

        static List<Lost> ExFat(Volume v, byte[] b, CancellationToken ct)
        {
            int bps = 1 << b[108]; if (b[108] < 9 || b[108] > 12 || b[109] > 25 - b[108]) return new List<Lost>(); var s = new Fs { V = v, Bits = 33, Clus = bps << b[109], Data = U32(b, 88) * (long)bps, FatAt = U32(b, 80) * (long)bps, Count = U32(b, 92), Ct = ct }; long fl = U32(b, 84) * (long)bps; if (fl > 1 << 30) return new List<Lost>(); s.Fat = v.Bytes(s.FatAt, (int)fl);
            var root = s.Chain(U32(b, 96), 1 << 26); for (int o = 0; o + 32 <= root.Length && root[o] != 0; o += 32) if (root[o] == 0x81) { var m = s.Chain(U32(root, o + 20), 1 << 30); if (m.Length * 8L >= s.Count) s.Ex = new System.Collections.BitArray(m); break; } if (s.Ex == null) return s.Out; ExDir(s, root, "", false, 0); return s.Out;
        }
        static void ExDir(Fs s, byte[] d, string path, bool gone, int depth)
        {
            for (int o = 0; o + 96 <= d.Length; o += 32)
            {
                s.Ct.ThrowIfCancellationRequested(); int t = d[o]; if (t == 0) { if (gone) return; continue; } if ((t & 0x7F) != 0x05) continue; bool del = (t & 0x80) == 0; int n = d[o + 1]; if (n < 2 || n > 18 || o + 32 * (n + 1) > d.Length || (d[o + 32] & 0x7F) != 0x40) continue;
                int e = o + 32, nl = d[e + 3], fl = d[e + 1]; long c0 = U32(d, e + 20), size = I64(d, e + 24); var q = new StringBuilder(); bool okName = true; for (int i = 2; i <= n && q.Length < nl; i++) { if ((d[o + 32 * i] & 0x7F) != 0x41) { okName = false; break; } q.Append(Encoding.Unicode.GetString(d, o + 32 * i + 2, 30)); } if (!okName || q.Length < nl) continue; string name = q.ToString(0, nl); bool dir = (U16(d, o + 4) & 0x10) != 0, dead = gone || del; o += 32 * n; if (name.Any(c => c < 32)) continue;
                if (c0 < 2 || c0 >= s.Count + 2 || size <= 0 || size > s.Count * (long)s.Clus) continue; bool flat = (fl & 2) != 0;
                if (dir) { if (depth > 30 || !s.Seen.Add(c0)) continue; var sub = flat ? s.V.Bytes(s.At(c0), (int)Math.Min(size, 1 << 26)) : dead ? s.V.Bytes(s.At(c0), s.Clus) : s.Chain(c0, 1 << 26); if (dead && s.Used(c0)) continue; ExDir(s, sub, path == "" ? name : path + "\\" + name, dead, depth + 1); continue; }
                if (!dead) continue; var f = new Lost { Name = name, Path = path, Size = size }; long need = (size + s.Clus - 1) / s.Clus, hit = 0; try { uint w = U32(d, o - 32 * n + 12); f.When = new DateTime(1980 + (int)(w >> 25), (int)(w >> 21 & 15), (int)(w >> 16 & 31), (int)(w >> 11 & 31), (int)(w >> 5 & 63), Math.Min(59, (int)(w & 31) * 2), DateTimeKind.Local).ToUniversalTime(); } catch { }
                if (flat) { if (c0 + need > s.Count + 2) continue; f.Parts.Add(new KeyValuePair<long, long>(s.At(c0), need * s.Clus)); for (long c = c0; c < c0 + need; c++) if (s.Used(c)) hit++; }
                else { long c = c0; var l = new List<long>(); while (c >= 2 && c < s.Count + 2 && l.Count < need) { l.Add(c); c = s.Next(c); } if (l.Count == need) foreach (var x in l) { f.Parts.Add(new KeyValuePair<long, long>(s.At(x), s.Clus)); if (s.Used(x)) hit++; } else if (s.Used(c0)) hit = need; else { Follow(s, f, c0); f.Damaged = .1; } }
                if (hit > 0) f.Damaged = (double)hit / need; if (f.Parts.Count > 0) s.Out.Add(f);
            }
        }

        // ---------- busca pelo conteúdo ----------
        static int Find(byte[] b, int n, byte[] what, int from) { for (int i = from; i <= n - what.Length; i++) { int k = 0; while (k < what.Length && b[i + k] == what[k]) k++; if (k == what.Length) return i; } return -1; }
        /// <summary>Tamanho do arquivo que começa em "at", lido da própria estrutura do formato. Zero quando não fecha: melhor omitir do que devolver lixo.</summary>
        static long Measure(Volume v, long at, byte[] h, out string ext)
        {
            ext = null; long lim = v.Length - at; Func<string, int, bool> has = (s, o) => { for (int i = 0; i < s.Length; i++) if (h[o + i] != s[i]) return false; return true; };
            if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF && h[3] >= 0xC0)
            {
                ext = ".jpg"; long p = 2; for (int i = 0; i < 400; i++) { var m = v.Bytes(at + p, 4); if (m[0] != 0xFF) return 0; if (m[1] == 0xFF) { p++; continue; } if (m[1] == 0xD9) return p + 2; int len = m[2] << 8 | m[3]; if (len < 2 || m[1] < 0xC0 && m[1] != 1) return 0; p += 2 + len; if (p > Math.Min(lim, 80L << 20)) return 0; if (m[1] != 0xDA) continue; long z = Scan(v, at + p, Math.Min(lim - p, 80L << 20), null); if (z < 0) return 0; p += z; }
                return 0;
            }
            if (has("\u0089PNG\r\n\u001a\n", 0)) { ext = ".png"; long p = 8; for (int i = 0; i < 200000; i++) { var c = v.Bytes(at + p, 8); long len = Be32(c, 0); for (int k = 4; k < 8; k++) if (!(c[k] >= 'A' && c[k] <= 'Z' || c[k] >= 'a' && c[k] <= 'z')) return 0; p += 12 + len; if (p > lim) return 0; if (c[4] == 'I' && c[5] == 'E' && c[6] == 'N' && c[7] == 'D') return p; } return 0; }
            if (has("RIFF", 0)) { long n = U32(h, 4) + 8L; ext = has("WAVE", 8) ? ".wav" : has("AVI ", 8) ? ".avi" : has("WEBP", 8) ? ".webp" : null; return ext == null || n < 44 || n > lim ? 0 : n; }
            if (has("ftyp", 4) && Be32(h, 0) >= 8 && Be32(h, 0) < 256) { ext = has("heic", 8) || has("mif1", 8) ? ".heic" : has("M4A", 8) ? ".m4a" : has("qt", 8) ? ".mov" : ".mp4"; long p = 0; bool moov = false, any = false; for (int i = 0; i < 5000; i++) { if (p + 8 > lim) break; var c = v.Bytes(at + p, 16); long n = Be32(c, 0); string ty = Encoding.ASCII.GetString(c, 4, 4); if (Array.IndexOf(Boxes, ty) < 0) break; if (n == 1) n = Be32(c, 8) << 32 | Be32(c, 12); if (n < 8 || p + n > lim) return 0; if (ty == "moov" || ty == "meta") moov = true; if (ty == "mdat") any = true; p += n; } return moov && any ? p : 0; }
            if (has("%PDF-1", 0) || has("%PDF-2", 0)) { ext = ".pdf"; return Tail(v, at, Math.Min(lim, 300L << 20), Encoding.ASCII.GetBytes("%%EOF"), Encoding.ASCII.GetBytes("%PDF-")); }
            if (has("PK\u0003\u0004", 0) && h[4] < 64 && h[5] == 0) { long n = Zip(v, at, lim); if (n == 0) return 0; string all = Encoding.ASCII.GetString(h, 30, 90); ext = ".zip"; if (all.Contains("[Content_Types]") || all.Contains("_rels/") || all.Contains("word/") || all.Contains("xl/") || all.Contains("ppt/")) { var t = Encoding.ASCII.GetString(v.Bytes(at + Math.Max(0, n - 65536), (int)Math.Min(n, 65536))); ext = t.Contains("word/") ? ".docx" : t.Contains("xl/") ? ".xlsx" : t.Contains("ppt/") ? ".pptx" : t.Contains("3D/") ? ".3mf" : ".zip"; } else if (all.StartsWith("mimetypeapplication/vnd.oasis")) ext = all.Contains("spreadsheet") ? ".ods" : ".odt"; return n; }
            if (has("BM", 0) && U32(h, 6) == 0 && U32(h, 14) == 40 && U16(h, 26) == 1) { ext = ".bmp"; long n = U32(h, 2); return n > 54 && n <= Math.Min(lim, 200L << 20) ? n : 0; }
            return 0;
        }
        static readonly string[] Boxes = "ftyp moov mdat free skip wide udta uuid meta moof mfra sidx styp pnot emsg prft".Split(' ');
        /// <summary>Dentro dos dados de um JPEG, acha o próximo marcador de verdade.</summary>
        static long Scan(Volume v, long at, long lim, object _) { var b = new byte[65536]; for (long p = 0; p < lim; p += b.Length - 1) { int n = v.Read(at + p, b, 0, b.Length); if (n < 2) return -1; for (int i = 0; i + 1 < n; i++) if (b[i] == 0xFF && b[i + 1] != 0 && b[i + 1] != 0xFF && (b[i + 1] < 0xD0 || b[i + 1] > 0xD7)) return p + i; } return -1; }
        /// <summary>Último fim de arquivo antes de outro começo (PDF pode ter vários finais).</summary>
        static long Tail(Volume v, long at, long lim, byte[] end, byte[] head)
        {
            var b = new byte[1 << 18]; long last = 0; for (long p = 0; p < lim; p += b.Length - 16) { int n = v.Read(at + p, b, 0, b.Length); if (n < 16) break; int stop = n; for (int i = p == 0 ? 16 : 0; (i = Find(b, n, head, i)) >= 0; i++) if ((at + p + i) % 512 == 0) { stop = i; break; } for (int i = 0; (i = Find(b, stop, end, i)) >= 0; i++) last = p + i + end.Length; if (stop < n) break; if (last > 0 && p > last + (4 << 20)) break; } return last;
        }
        static long Zip(Volume v, long at, long lim)
        {
            lim = Math.Min(lim, 4L << 30); var sig = new byte[] { 0x50, 0x4B, 5, 6 }; var b = new byte[1 << 18]; for (long p = 0; p < lim; p += b.Length - 32) { int n = v.Read(at + p, b, 0, b.Length); if (n < 22) return 0; for (int i = 0; (i = Find(b, n, sig, i)) >= 0; i++) { if (i + 22 > n) break; long cs = U32(b, i + 12), co = U32(b, i + 16), e = p + i; if (co + cs == e || co == 0xFFFFFFFF) return e + 22 + U16(b, i + 20); } } return 0;
        }
        static List<Lost> Carve(Volume v, List<Lost> known, Action<string> log, CancellationToken ct)
        {
            var used = v.Used(); var l = new List<Lost>(); var b0 = v.Bytes(0, 512); string fs = Encoding.ASCII.GetString(b0, 3, 8); int clus = 0; long data = 0; var nd = v.NtfsData();
            if (nd != null) clus = BitConverter.ToInt32(nd, 44); else if (fs == "EXFAT   ") { clus = (1 << b0[108]) << b0[109]; data = U32(b0, 88) * (long)(1 << b0[108]); } else if (used != null && U16(b0, 11) >= 512 && b0[13] > 0) { int bps = U16(b0, 11); clus = bps * b0[13]; long fsz = U16(b0, 22) != 0 ? U16(b0, 22) : U32(b0, 36); data = (U16(b0, 14) + b0[16] * fsz + (U16(b0, 17) * 32 + bps - 1) / bps) * bps; } if (clus == 0) used = null;
            var have = new HashSet<long>(known.Where(f => f.Parts.Count > 0 && f.Damaged < 1).Select(f => f.Parts[0].Key)); int step = 512; var b = new byte[(1 << 20) + 512]; long skip = 0; int num = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); log("Procurando pelo conteúdo" + (used == null ? " no disco inteiro" : " no espaço livre"));
            for (long p = 0; p < v.Length; p += 1 << 20)
            {
                ct.ThrowIfCancellationRequested(); if (used != null && p >= data) { bool free = false; for (long c = (p - data) / clus; c <= (p + (1 << 20) - data) / clus && c < used.Length; c++) if (!used[(int)c]) { free = true; break; } if (!free) { Maintenance.Progress(100.0 * p / v.Length); continue; } }
                int n = v.Read(p, b, 0, b.Length);
                for (int i = 0; i + 512 <= n && i < 1 << 20; i += step)
                {
                    byte c = b[i]; if (c != 0xFF && c != 0x89 && c != 'R' && c != '%' && c != 'P' && c != 'B' && c != 0) continue; if (c == 0 && b[i + 4] != 'f') continue; long at = p + i; if (at < skip) continue; if (used != null) { if (at < data) continue; long k = (at - data) / clus; if (k >= used.Length || used[(int)k]) continue; } if (have.Contains(at)) continue;
                    var h = new byte[512]; Buffer.BlockCopy(b, i, h, 0, 512); string ext; long size = Measure(v, at, h, out ext); if (size < 128 || ext == null) continue; num++; var f = new Lost { Name = "recuperado-" + num.ToString("00000") + ext, Path = "Sem nome original", Size = size, Parts = { new KeyValuePair<long, long>(at, size) } }; l.Add(f); skip = at + size;
                }
                Maintenance.Progress(100.0 * p / v.Length); if (sw.ElapsedMilliseconds > 700) { sw.Restart(); Chart(known.Concat(l), Util.Bytes(p) + " lidos de " + Util.Bytes(v.Length)); }
            }
            return l;
        }

        // ---------- uso ----------
        static void Chart(IEnumerable<Lost> l, string small) { var a = l.ToList(); Maintenance.Show(a.GroupBy(f => Kind(f.Name)).Select(g => new Slice { Name = g.Key, Value = g.Count() }).OrderByDescending(x => x.Value).ToList(), a.Count.ToString("N0"), small); }
        public static List<Lost> Search(string letter, bool deep, Action<string> log, CancellationToken ct)
        {
            using (var v = new Volume(letter))
            {
                var b = v.Bytes(0, 512); string fs = Encoding.ASCII.GetString(b, 3, 8); List<Lost> l; log("Lendo os registros de arquivos apagados do disco " + letter + ":");
                if (fs == "NTFS    ") l = Ntfs(v, log, ct); else if (fs == "EXFAT   ") l = ExFat(v, b, ct); else if (b[510] == 0x55 && b[511] == 0xAA && (Encoding.ASCII.GetString(b, 82, 3) == "FAT" || Encoding.ASCII.GetString(b, 54, 3) == "FAT")) l = Fat(v, b, ct); else { l = new List<Lost>(); log("O sistema de arquivos não foi reconhecido" + (deep ? "." : ": use a busca profunda.")); }
                // SSD com TRIM devolve zeros: o nome ainda existe, o conteúdo não.
                int k = 0; foreach (var f in l.Where(f => f.Damaged < 1 && f.Size > 0).OrderBy(f => f.Parts.Count == 0 ? 0 : f.Parts[0].Key)) { if (++k % 500 == 0) ct.ThrowIfCancellationRequested(); var h = Head(v, f); if (f.Inline == null && Zero(h, h.Length)) f.Empty = true; else if (Match(f.Name, h) == false) f.Damaged = 1; }
                if (deep) l.AddRange(Carve(v, l.Where(f => !f.Empty).ToList(), log, ct)); if (v.BadBlocks > 0) log("Atenção: " + v.BadBlocks + " trechos do disco não puderam ser lidos. O disco pode estar falhando: copie o que importa antes de usá-lo."); return l;
            }
        }
        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            string s = Source; if (s == null) throw new Exception("Escolha o disco onde os arquivos estavam."); var all = Search(s, Deep, log, ct); scanned = s; string q = (Filter ?? "").Trim(); if (q != "") all = all.Where(f => (f.Path + "\\" + f.Name).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var good = all.Where(f => !f.Empty && f.Damaged < 1).ToList(); int empty = all.Count(f => f.Empty), dead = all.Count(f => !f.Empty && f.Damaged >= 1); var l = new List<Item>();
            foreach (var g in good.GroupBy(f => Kind(f.Name)).OrderBy(g => g.Key == "Outros").ThenByDescending(g => g.Count())) { int part = g.Count(f => f.Damaged > 0); l.Add(new Item { Key = g.Key, Name = g.Key + ": " + g.Count().ToString("N0") + (g.Count() == 1 ? " arquivo" : " arquivos"), Detail = Util.Bytes(g.Sum(f => (double)f.Size)) + (part > 0 ? " · " + part + " podem estar incompletos" : "") + " · " + string.Join(", ", g.OrderByDescending(f => f.When).Take(4).Select(f => f.Name)), Bytes = g.Sum(f => f.Size), Checked = g.Key != "Outros", Tag = g.ToList() }); }
            if (dead > 0) log(dead.ToString("N0") + " arquivos já foram substituídos por outros e não têm volta."); if (empty > 0) log(empty.ToString("N0") + " arquivos têm só o nome: o SSD já apagou o conteúdo (TRIM)."); if (l.Count == 0) log(Deep ? "Nenhum arquivo recuperável foi encontrado." : "Nada recuperável na busca rápida. Tente a busca profunda."); Maintenance.Progress(100); return l;
        }
        static string Safe(string s) { var bad = Path.GetInvalidFileNameChars(); var c = s.Select(x => bad.Contains(x) ? '_' : x).ToArray(); string r = new string(c).Trim().TrimEnd('.'); if (r == "") r = "_"; string b = r.Split('.')[0]; if (System.Text.RegularExpressions.Regex.IsMatch(b, "^(con|prn|aux|nul|com[0-9]|lpt[0-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) r = "_" + r; return r.Length > 120 ? r.Substring(0, 100) + Path.GetExtension(r) : r; }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { Save(scanned, Dest, sel.SelectMany(i => (List<Lost>)i.Tag).ToList(), log, ct); }
        public static int Save(string letter, string dest, List<Lost> files, Action<string> log, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(dest)) throw new Exception("escolha a pasta onde salvar."); string root = Path.GetPathRoot(Path.GetFullPath(dest)); if (root.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase)) throw new Exception("salve em outro disco. Gravar no mesmo disco destruiria o que ainda dá para recuperar.");
            long need = files.Sum(f => f.Size); if (!root.StartsWith(@"\\")) { long free = new DriveInfo(root).AvailableFreeSpace; if (need > free - (200L << 20)) throw new Exception("faltam " + Util.Bytes(need - free + (200L << 20)) + " livres em " + root + "."); }
            string top = Path.Combine(dest, "Recuperados de " + letter + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss")); Directory.CreateDirectory(top); int ok = 0, bad = 0; long done = 0; var buf = new byte[1 << 18];
            using (var v = new Volume(letter)) foreach (var f in files.OrderBy(f => f.Parts.Count == 0 ? 0 : f.Parts[0].Key))
                {
                    ct.ThrowIfCancellationRequested(); string dir = Path.Combine(new[] { top }.Concat((f.Path ?? "").Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(Safe)).ToArray()); if (dir.Length > 200) dir = Path.Combine(top, "Caminhos longos"); string p = null;
                    try
                    {
                        Directory.CreateDirectory(dir); p = Path.Combine(dir, Safe(f.Name)); for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, Path.GetFileNameWithoutExtension(Safe(f.Name)) + " (" + i + ")" + Path.GetExtension(Safe(f.Name)));
                        using (var o = new FileStream(p, FileMode.CreateNew)) { if (f.Inline != null) o.Write(f.Inline, 0, f.Inline.Length); else { long left = f.Size; foreach (var x in f.Parts) for (long k = 0; k < x.Value && left > 0;) { ct.ThrowIfCancellationRequested(); int n = (int)Math.Min(Math.Min(buf.Length, x.Value - k), left); if (x.Key < 0) Array.Clear(buf, 0, n); else { int g = v.Read(x.Key + k, buf, 0, n); if (g < n) Array.Clear(buf, g, n - g); } o.Write(buf, 0, n); k += n; left -= n; done += n; Maintenance.Progress(100.0 * done / Math.Max(1, need)); } } }
                        if (f.When.Year > 1980) try { File.SetLastWriteTimeUtc(p, f.When); } catch { } ok++;
                    }
                    catch (OperationCanceledException) { if (p != null) try { File.Delete(p); } catch { } throw; }
                    catch (Exception e) { bad++; if (bad <= 5) log("Não salvou " + f.Name + ": " + e.Message); }
                }
            log(ok.ToString("N0") + " arquivos salvos em " + top + (bad > 0 ? ". " + bad + " não puderam ser salvos." : ".")); log("Abra alguns para conferir: um arquivo que estava fragmentado pode sair incompleto."); return ok;
        }
    }
}
