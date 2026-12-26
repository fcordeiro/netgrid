using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace NetGrid
{
    /// <summary>Arquivos suspeitos saem do lugar, mas não são destruídos: ficam sem poder ser executados e podem voltar.</summary>
    public static class Quarantine
    {
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetGrid", "Quarentena"); } }
        public static void Put(string file, string why, bool copy = false)
        {
            RegFix.Secure(Folder); string id = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + " " + Guid.NewGuid().ToString("N").Substring(0, 6), q = Path.Combine(Folder, id + ".quarentena"); File.WriteAllLines(Path.Combine(Folder, id + ".txt"), new[] { file, why, copy ? "copia" : "movido" });
            try { var a = File.GetAttributes(file); if (copy) File.Copy(file, q); else { File.SetAttributes(file, FileAttributes.Normal); try { File.Move(file, q); } catch { try { File.SetAttributes(file, a); File.Delete(q); } catch { } throw; } } File.SetAttributes(q, FileAttributes.Normal); }
            catch { try { File.Delete(Path.Combine(Folder, id + ".txt")); } catch { } throw; }
        }
        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); if (Directory.Exists(Folder)) foreach (var f in new DirectoryInfo(Folder).GetFiles("*.quarentena").OrderByDescending(f => f.Name)) { string t = Path.ChangeExtension(f.FullName, ".txt"); if (!File.Exists(t)) continue; var s = File.ReadAllLines(t); if (s.Length < 2) continue; l.Add(new Item { Key = f.FullName, Name = Path.GetFileName(s[0]), Detail = f.Name.Substring(0, 16).Replace(" ", " às ").Replace("-", "/") + " · " + s[1] + " · " + s[0], Tag = s[0], Bytes = f.Length }); } if (l.Count == 0) l.Add(new Item { Name = "Nenhum arquivo isolado", Detail = "O que for isolado por “Limpar pendrive infectado” e “Reputação na nuvem” aparece aqui", Locked = true }); return l;
        }
        public static void Restore(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            foreach (var i in sel) { ct.ThrowIfCancellationRequested(); string to = (string)i.Tag; try { if (File.Exists(to)) { if (!to.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) throw new Exception("já existe um arquivo com esse nome em " + to); File.Delete(to); } Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Move(i.Key, to); File.Delete(Path.ChangeExtension(i.Key, ".txt")); log("Devolvido: " + to); } catch (Exception e) { log("Não devolveu " + i.Name + ": " + e.Message); } }
        }
    }

    /// <summary>Vacina, desinfecção e apagamento de unidades removíveis.</summary>
    public static class Usb
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string n, uint acc, int share, IntPtr sa, int disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFilePointerEx(SafeFileHandle h, long p, IntPtr n, int m);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int w, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int r, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateDirectoryW(string p, IntPtr sa);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool RemoveDirectoryW(string p);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern uint GetFileAttributesW(string p);

        // ---------- quais unidades ----------
        /// <summary>Barramento da unidade (7 = USB). −1 quando não dá para saber.</summary>
        public static int Bus(string letter) { using (var h = CreateFile(@"\\.\" + letter + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) { if (h.IsInvalid) return -1; var o = new byte[1024]; int got; return DeviceIoControl(h, 0x2D1400, new byte[12], 12, o, o.Length, out got, IntPtr.Zero) && got >= 32 ? BitConverter.ToInt32(o, 28) : -1; } }
        static bool Same(string path, string letter) { return !string.IsNullOrEmpty(path) && path.StartsWith(letter + ":", StringComparison.OrdinalIgnoreCase); }
        /// <summary>Trava do apagamento total: só pendrive, cartão ou HD USB; nunca o Windows, a paginação ou o disco de onde o NetGrid roda.</summary>
        public static bool Allowed(string letter)
        {
            if (letter == null || letter.Length != 1 || !char.IsLetter(letter[0]) || Same(Environment.SystemDirectory, letter) || Same(Util.BaseDir, letter) || Same(Path.GetTempPath(), letter) || File.Exists(letter + @":\pagefile.sys") || File.Exists(letter + @":\Windows\System32\ntoskrnl.exe")) return false;
            var t = new DriveInfo(letter).DriveType; int bus = Bus(letter); return bus == 7 && (t == DriveType.Removable || t == DriveType.Fixed) || (bus == 12 || bus == 13) && t == DriveType.Removable;
        }
        public static List<DriveInfo> Drives() { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable || d.DriveType == DriveType.Fixed && Bus(d.Name.Substring(0, 1)) == 7).ToList(); }
        static string Title(DriveInfo d) { try { return d.IsReady ? (d.VolumeLabel == "" ? "sem nome" : d.VolumeLabel) + ", " + Util.Bytes(d.TotalSize) : "não formatado ou corrompido"; } catch { return "ilegível"; } }

        // ---------- vacina ----------
        static bool There(string p) { return GetFileAttributesW(p) != 0xFFFFFFFF; }
        static string Lock1(string root) { return @"\\?\" + root + @"autorun.inf\vacina.."; }
        static string Lock2(string root) { return @"\\?\" + root + @"autorun.inf\nul"; } // o único nome que resistiu a rd /s, .NET e PowerShell em FAT32
        public static bool Vaccinated(string root) { return Directory.Exists(root + "autorun.inf") && (There(Lock1(root)) || There(Lock2(root))); }
        /// <summary>Uma pasta autorun.inf com um nome que o Windows não consegue apagar do jeito comum impede que um vírus grave o arquivo ali.</summary>
        public static void Vaccinate(string root)
        {
            string p = root + "autorun.inf"; if (File.Exists(p)) Quarantine.Put(p, "autorun.inf do pendrive"); if (!Directory.Exists(p)) Directory.CreateDirectory(p); File.SetAttributes(p, FileAttributes.Directory);
            if (!There(Lock1(root))) CreateDirectoryW(Lock1(root), IntPtr.Zero); if (!There(Lock2(root))) CreateDirectoryW(Lock2(root), IntPtr.Zero); File.SetAttributes(p, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly); if (!Vaccinated(root)) throw new Exception("o pendrive não aceitou a vacina. Confira se ele está protegido contra gravação.");
        }
        public static void Unvaccinate(string root) { string p = root + "autorun.inf"; if (!Directory.Exists(p)) return; File.SetAttributes(p, FileAttributes.Directory); RemoveDirectoryW(Lock1(root)); RemoveDirectoryW(Lock2(root)); if (!RemoveDirectoryW(@"\\?\" + p)) throw new Win32Exception(); }

        static readonly RegChange[] PcRules = {
            new RegChange { Path = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", Value = "NoDriveTypeAutoRun", Num = 255 }, new RegChange { Path = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers", Value = "DisableAutoplay", Num = 1 },
            new RegChange { Path = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\IniFileMapping\Autorun.inf", Value = "", New = "@SYS:DoesNotExist" } };
        static bool Done(RegChange c) { using (var k = RegFix.Open(c.Path)) { var v = k == null ? null : k.GetValue(c.Value); return v != null && v.ToString() == (c.Num == null ? c.New : c.Num.ToString()); } }
        public static int[] Score = { 0, 0 };
        public static List<Item> VaccineList(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); bool pc = PcRules.All(Done); int on = pc ? 1 : 0, all = 1; l.Add(new Item { Key = "pc", Name = pc ? "Este computador já está vacinado" : "Vacinar este computador", Detail = pc ? "Nada inicia sozinho de pendrive, CD ou cartão. Para desfazer, use “Restaurar backup do registro”" : "Desliga o início automático de qualquer unidade, com backup do registro", Locked = pc, Checked = !pc });
            foreach (var d in Drives()) { string r = d.Name; if (!d.IsReady) { l.Add(new Item { Name = "Pendrive " + r.Substring(0, 2), Detail = Title(d) + ". Use “Recuperar arquivos” antes de formatar", Locked = true }); continue; } bool v = Vaccinated(r); all++; if (v) on++; l.Add(new Item { Key = v ? "-" : "+", Tag = r, Name = (v ? "Remover a vacina de " : "Vacinar ") + r.Substring(0, 2) + " (" + Title(d) + ")", Detail = v ? "Já está vacinado" : "Impede que um vírus crie o arquivo de início automático nele", Checked = !v }); }
            if (all == 1) l.Add(new Item { Name = "Nenhum pendrive conectado", Detail = "Conecte um e abra esta ferramenta de novo", Locked = true }); Score = new[] { on, all }; return l;
        }
        public static void VaccineRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            foreach (var i in sel) { ct.ThrowIfCancellationRequested(); if (i.Key == "pc") RegFix.Fix(new List<Item> { new Item { Name = "Início automático desligado", Tag = PcRules.Where(c => !Done(c)).ToList() } }, "vacina", null, log, ct); else if (i.Key == "+") { Vaccinate((string)i.Tag); log("Vacinado: " + i.Tag); } else if (i.Key == "-") { Unvaccinate((string)i.Tag); log("Vacina removida: " + i.Tag); } }
        }

        // ---------- desinfecção ----------
        static readonly string[] Normal = { "system volume information", "$recycle.bin", "recycler", "autorun.inf", "desktop.ini", "thumbs.db", ".trashes", ".fseventsd", ".spotlight-v100", ".ds_store", "indexervolumeguid", "bootmgr", "boot" };
        public static List<Item> Suspects(string root)
        {
            var l = new List<Item>(); Action<Sev, string, string, string, string> add = (s, n, d, key, path) => l.Add(new Item { Sev = s, Name = n, Detail = d, Key = key, Tag = path, Checked = true, Bytes = 1 }); FileSystemInfo[] all; try { all = new DirectoryInfo(root).GetFileSystemInfos(); } catch { return l; } var dirs = new HashSet<string>(all.OfType<DirectoryInfo>().Select(d => d.Name.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var e in all)
            {
                string n = e.Name, x = e.Extension.ToLowerInvariant(); bool dir = e is DirectoryInfo, hid = (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0; if (!dir && n.Equals("autorun.inf", StringComparison.OrdinalIgnoreCase)) { string o = ""; try { var m = Regex.Match(File.ReadAllText(e.FullName), @"(?im)^\s*(open|shellexecute|shell\\[^=]*command)\s*=\s*(.+)$"); if (m.Success) o = "Manda abrir: " + m.Groups[2].Value.Trim(); } catch { } add(o == "" ? Sev.Warn : Sev.Crit, "Início automático em " + root, o == "" ? "Arquivo autorun.inf" : o, "q", e.FullName); continue; }
                if (Normal.Contains(n.ToLowerInvariant())) continue;
                if (x == ".lnk") { string t = "", a = ""; try { dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic q = sh.CreateShortcut(e.FullName); t = q.TargetPath; a = q.Arguments; } catch { } if (Regex.IsMatch(Path.GetFileName(t ?? ""), @"^(cmd|powershell|pwsh|wscript|cscript|mshta|rundll32|regsvr32|msiexec|conhost|forfiles)\.exe$", RegexOptions.IgnoreCase)) { add(Sev.Crit, "Atalho falso: " + n, "Abre " + Path.GetFileName(t) + " " + (a.Length > 120 ? a.Substring(0, 120) + "…" : a), "q", e.FullName); continue; } }
                if (!dir && Regex.IsMatch(x, @"^\.(vbs|vbe|js|jse|wsf|wsh|hta|scr|pif|com)$")) { add(hid ? Sev.Crit : Sev.Warn, "Script na raiz: " + n, "Tipo de arquivo muito usado por vírus de pendrive" + (hid ? ", e está oculto" : ""), "q", e.FullName); continue; }
                if (x == ".exe" && (hid || dirs.Contains(Path.GetFileNameWithoutExtension(n).Trim()))) { add(Sev.Crit, "Programa disfarçado: " + n, hid ? "Está oculto na raiz do pendrive" : "Tem o mesmo nome de uma pasta", "q", e.FullName); continue; }
                if (hid) add(Sev.Info, (dir ? "Pasta escondida: " : "Arquivo escondido: ") + (n.Trim(' ', '\u00A0') == "" ? "(sem nome)" : n), "Será mostrada de novo", "h", e.FullName);
            }
            return l;
        }
        public static List<Item> CleanList(Action<string> log, CancellationToken ct)
        {
            var ds = Drives().Where(d => d.IsReady).ToList(); if (ds.Count == 0) throw new Exception("Nenhum pendrive conectado."); var l = new List<Item>(); foreach (var d in ds) { ct.ThrowIfCancellationRequested(); log("Conferindo " + d.Name + " " + Title(d)); l.AddRange(Suspects(d.Name)); } l.Add(new Item { Key = "av", Name = "Examinar com o Microsoft Defender", Detail = "Todos os arquivos de " + string.Join(", ", ds.Select(d => d.Name.Substring(0, 2))), Tag = string.Join("|", ds.Select(d => d.Name)), Checked = true, Bytes = 1 });
            int c = l.Count(i => i.Sev == Sev.Crit), w = l.Count(i => i.Sev == Sev.Warn); Maintenance.Found(w, c, c + w == 0 ? "Nenhum sinal de vírus de pendrive" : c + w == 1 ? "1 arquivo suspeito" : c + w + " arquivos suspeitos"); return l;
        }
        public static void CleanRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            foreach (var i in sel.OrderBy(i => i.Key == "q" ? 0 : i.Key == "h" ? 1 : 2))
            {
                ct.ThrowIfCancellationRequested(); string p = (string)i.Tag; if (i.Key == "av") { foreach (var r in p.Split('|')) { log("Examinando " + r); Threats.Mp("-Scan -ScanType 3 -File \"" + r + "\"", log, ct); } continue; }
                try { if (i.Key == "q") { Quarantine.Put(p, i.Name); log("Em quarentena: " + p); } else { var a = File.GetAttributes(p) & ~(FileAttributes.Hidden | FileAttributes.System); File.SetAttributes(p, a); if ((a & FileAttributes.Directory) != 0 && Path.GetFileName(p).Trim(' ', '\u00A0') == "") { string n = Path.Combine(Path.GetPathRoot(p), "Arquivos que o vírus escondeu"); for (int k = 2; Directory.Exists(n); k++) n = Path.Combine(Path.GetPathRoot(p), "Arquivos que o vírus escondeu " + k); Directory.Move(p, n); p = n; } log("Visível de novo: " + p); } } catch (Exception e) { log("Falhou em " + p + ": " + e.Message); }
            }
        }

        // ---------- apagamento ----------
        static string Serial(string letter) { try { var d = new DriveInfo(letter); var o = Util.Wmi("SELECT VolumeSerialNumber FROM Win32_LogicalDisk WHERE DeviceID='" + letter + ":'").FirstOrDefault(); return (o == null ? "" : o.S("VolumeSerialNumber")) + "|" + (d.IsReady ? d.TotalSize : 0); } catch { return "?"; } }
        public static List<Item> WipeList(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); foreach (var d in Drives()) { string k = d.Name.Substring(0, 1); if (!Allowed(k)) continue; string use = ""; try { if (d.IsReady) use = Util.Bytes(d.TotalSize - d.TotalFreeSpace) + " em uso. Na raiz: " + string.Join(", ", new DirectoryInfo(d.Name).GetFileSystemInfos().Where(x => (x.Attributes & FileAttributes.System) == 0).Take(5).Select(x => x.Name)); } catch { } l.Add(new Item { Key = k, Name = "Apagar " + k + ": (" + Title(d) + ")", Detail = use, Tag = Serial(k), Checked = false }); }
            if (l.Count == 0) l.Add(new Item { Name = "Nenhum pendrive conectado", Detail = "Só aparecem unidades USB e cartões. Discos internos nunca são listados", Locked = true }); return l;
        }
        public static void WipeRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            if (sel.Count > 1) throw new Exception("apague um pendrive de cada vez."); var i = sel[0]; if (!Allowed(i.Key)) throw new Exception("esta unidade não pode ser apagada."); if (Serial(i.Key) != (string)i.Tag) throw new Exception("o pendrive foi trocado depois da lista. Abra a ferramenta de novo."); var d = new DriveInfo(i.Key); string fs = null; long size = 0; try { if (d.IsReady) { fs = d.DriveFormat; size = d.TotalSize; } } catch { }
            bool all = false; try { Overwrite(i.Key, log, ct); all = true; }
            finally { log(all ? "Formatando" : "Formatando para o pendrive voltar a funcionar. Atenção: nem tudo foi apagado"); Format(i.Key, fs == "NTFS" || fs == "FAT32" && size <= 32L << 30 ? fs : "exFAT"); }
            log("Pendrive apagado, conferido e pronto para uso.");
        }
        static void Format(string letter, string fs) { var r = Util.Run(Util.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; Format-Volume -DriveLetter " + letter + " -FileSystem " + fs + " -Force -Confirm:$false | Out-Null\"", 180000); if (r.Code != 0) throw new Exception("os dados foram apagados, mas o Windows não formatou: " + (r.Err + r.Out).Trim()); }
        /// <summary>Grava dados aleatórios em todo o volume e relê amostras. Quem chama confere antes se a unidade pode ser apagada.</summary>
        internal static void Overwrite(string letter, Action<string> log, CancellationToken ct)
        {
            const int N = 1 << 22; int got; using (var h = CreateFile(@"\\.\" + letter + ":", 0xC0000000, 3, IntPtr.Zero, 3, 0xA0000000, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new Win32Exception(); bool locked = false; for (int i = 0; i < 20 && !(locked = DeviceIoControl(h, 0x90018, null, 0, null, 0, out got, IntPtr.Zero)); i++) { ct.ThrowIfCancellationRequested(); Thread.Sleep(300); } if (!locked) throw new Exception("o pendrive está em uso. Feche as janelas e programas que o usam e tente de novo."); if (!DeviceIoControl(h, 0x90020, null, 0, null, 0, out got, IntPtr.Zero)) throw new Win32Exception(); DeviceIoControl(h, 0x90083, null, 0, null, 0, out got, IntPtr.Zero);
                var o = new byte[8]; if (!DeviceIoControl(h, 0x7405C, null, 0, o, 8, out got, IntPtr.Zero)) throw new Win32Exception(); long len = BitConverter.ToInt64(o, 0); var rnd = new byte[N]; using (var g = RandomNumberGenerator.Create()) g.GetBytes(rnd); log("Gravando dados aleatórios em " + Util.Bytes(len));
                Action<long> stamp = p => { var b = BitConverter.GetBytes(p); for (int k = 0; k < N; k += 4096) Buffer.BlockCopy(b, 0, rnd, k, 8); };
                for (long p = 0; p < len; p += N) { ct.ThrowIfCancellationRequested(); stamp(p); int n = (int)Math.Min(N, len - p); if (!SetFilePointerEx(h, p, IntPtr.Zero, 0) || !WriteFile(h, rnd, n, out got, IntPtr.Zero) || got != n) throw new Exception("o pendrive recusou a gravação em " + Util.Bytes(p) + ": " + new Win32Exception().Message); Maintenance.Progress(94.0 * p / len); }
                log("Conferindo"); var back = new byte[N]; long parts = (len + N - 1) / N, step = Math.Max(1, parts / 48); for (long k = 0; k < parts; k += step) { ct.ThrowIfCancellationRequested(); long p = k * N; stamp(p); int n = (int)Math.Min(N, len - p); if (!SetFilePointerEx(h, p, IntPtr.Zero, 0) || !ReadFile(h, back, n, out got, IntPtr.Zero) || got != n) throw new Win32Exception(); for (int q = 0; q < n; q++) if (back[q] != rnd[q]) throw new Exception("a conferência falhou em " + Util.Bytes(p) + ". O pendrive pode ser falso ou estar com defeito."); Maintenance.Progress(94 + 5.0 * k / parts); }
                DeviceIoControl(h, 0x9001C, null, 0, null, 0, out got, IntPtr.Zero);
            }
        }

        /// <summary>true = HD mecânico, false = SSD, null = o disco não informa.</summary>
        public static bool? Spins(string letter)
        {
            using (var h = CreateFile(@"\\.\" + letter + ":", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null; int got; var q = new byte[12]; var o = new byte[16]; q[0] = 8; if (DeviceIoControl(h, 0x2D1400, q, 12, o, o.Length, out got, IntPtr.Zero) && got >= 9 && o[8] != 0) return false; // aceita TRIM
                q[0] = 7; o = new byte[16]; return DeviceIoControl(h, 0x2D1400, q, 12, o, o.Length, out got, IntPtr.Zero) && got >= 9 ? o[8] != 0 : (bool?)null;
            }
        }
        /// <summary>Motivo para não sobrescrever o espaço livre, ou null quando pode. Em SSD, isso só gasta a vida útil: o TRIM já descarta o conteúdo.</summary>
        public static string NoFreeWipe(string letter)
        {
            var s = Spins(letter); string m; if (new DriveInfo(letter).DriveType == DriveType.Removable) return s == false ? "É uma unidade sólida com TRIM, que já descarta o que é apagado" : null; var d = SystemInfo.Disks().FirstOrDefault(x => x.Letter.Equals(letter, StringComparison.OrdinalIgnoreCase)); m = d == null ? "" : d.Media;
            return s == false || m == "SSD" ? "Bloqueado: é um SSD. Sobrescrever só gasta a vida útil dele, e o TRIM já descarta o que é apagado" : s == true || m == "HD mecânico" ? null : "Bloqueado: não foi possível confirmar que é um HD mecânico";
        }
        public static List<Item> FreeList(Action<string> log, CancellationToken ct) { return DriveInfo.GetDrives().Where(d => (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady).Select(d => { string k = d.Name.Substring(0, 1), no = NoFreeWipe(k); return new Item { Key = k, Name = "Espaço livre de " + k + ": (" + Title(d) + ")", Detail = no ?? Util.Bytes(d.AvailableFreeSpace) + " livres", Locked = no != null }; }).ToList(); }
        public static void FreeRun(List<Item> sel, Action<string> log, CancellationToken ct) { foreach (var i in sel) { string no = NoFreeWipe(i.Key); if (no != null) throw new Exception(no + "."); log("Sobrescrevendo o espaço livre de " + i.Key + ":"); FreeWipe(i.Key, log, ct); } }

        // ---------- apagar arquivos escolhidos ----------
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle h, byte[] info);
        public static readonly List<string> Chosen = new List<string>();
        /// <summary>Motivo para recusar um arquivo ou pasta, ou null quando pode ser apagado.</summary>
        public static string Refuse(string path)
        {
            string p; try { p = Path.GetFullPath(path).TrimEnd('\\'); } catch { return "caminho inválido"; } if (p.Length < 4 || p.StartsWith(@"\\")) return "um disco inteiro ou pasta de rede não pode ser escolhido aqui"; bool dir = Directory.Exists(p); if (!dir && !File.Exists(p)) return "não existe mais";
            Func<Environment.SpecialFolder, string> f = x => Environment.GetFolderPath(x).TrimEnd('\\'); Func<string, string, bool> under = (a, b) => b != "" && (a + "\\").StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
            foreach (var s in new[] { f(Environment.SpecialFolder.Windows), f(Environment.SpecialFolder.ProgramFiles), f(Environment.SpecialFolder.ProgramFilesX86), f(Environment.SpecialFolder.CommonApplicationData), Util.BaseDir.TrimEnd('\\') }) if (under(p, s) || under(s, p)) return "pertence ao Windows, a programas ou ao NetGrid";
            string me = f(Environment.SpecialFolder.UserProfile), us = Path.GetDirectoryName(me); if (under(me, p) || Path.GetDirectoryName(p) != null && Path.GetDirectoryName(p).Equals(us, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(p + "\\", @"^[a-z]:\\users\\[^\\]+\\appdata\\((local|roaming|locallow)\\)?$", RegexOptions.IgnoreCase)) return "é a pasta de um usuário inteiro"; if (dir && new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }.Any(x => p.Equals(f(x), StringComparison.OrdinalIgnoreCase))) return "é uma pasta pessoal do Windows. Escolha os arquivos ou subpastas dentro dela";
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return "é um atalho para outro lugar ou um arquivo guardado na nuvem"; return null;
        }
        static List<FileInfo> Inside(string p, CancellationToken ct) { return Directory.Exists(p) ? Maintenance.Files(p, "*", true, ct).ToList() : new List<FileInfo> { new FileInfo(p) }; }
        public static List<Item> ShredList(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); foreach (var p in Chosen.ToList()) { string no = Refuse(p); if (no != null) { l.Add(new Item { Name = Path.GetFileName(p.TrimEnd('\\')) + ": não será apagado", Detail = p + ". Motivo: " + no, Locked = true, Sev = Sev.Warn }); continue; } var fs = Inside(p, ct); long b = 0; foreach (var x in fs) try { b += x.Length; } catch { } string k = p.Substring(0, 1); l.Add(new Item { Key = p, Name = Path.GetFileName(p.TrimEnd('\\')), Detail = (Directory.Exists(p) ? fs.Count + (fs.Count == 1 ? " arquivo, " : " arquivos, ") : "") + Util.Bytes(b) + " · " + p + (Spins(k) == false ? " · em SSD o resultado depende do TRIM" : ""), Checked = true, Bytes = b }); } return l;
        }
        public static void ShredRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            long all = Math.Max(1, sel.Sum(i => i.Bytes)), done = 0; int ok = 0, bad = 0; var vols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in sel)
            {
                string no = Refuse(i.Key); if (no == null && Inside(i.Key, ct).Any(f => (f.Attributes & FileAttributes.Compressed) != 0)) log("Atenção: há arquivos compactados pelo Windows em " + i.Key + ". Neles, partes antigas podem sobrar no espaço livre."); if (no != null) { log("Mantido " + i.Key + ": " + no); bad++; continue; } bool dir = Directory.Exists(i.Key); foreach (var f in Inside(i.Key, ct)) { ct.ThrowIfCancellationRequested(); try { Shred(f.FullName, n => { done += n; Maintenance.Progress(Math.Min(99, 100.0 * done / all)); }, ct); ok++; } catch (OperationCanceledException) { throw; } catch (Exception e) { bad++; if (bad < 20) log("Mantido " + f.FullName + ": " + e.Message); } } vols.Add(i.Key.Substring(0, 1));
                if (dir) foreach (var d in Directory.GetDirectories(i.Key, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length).Concat(new[] { i.Key })) try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(d); continue; } if (Directory.EnumerateFileSystemEntries(d).Any()) continue; string r = Path.Combine(Path.GetDirectoryName(d), Path.GetRandomFileName()); Directory.Move(d, r); Directory.Delete(r); } catch { }
                if (!File.Exists(i.Key) && !Directory.Exists(i.Key)) Chosen.Remove(i.Key);
            }
            foreach (var v in vols.Where(v => Spins(v) == false)) { log("Pedindo ao SSD " + v + ": que descarte os blocos apagados"); Util.Run(Util.Sys("defrag.exe"), v + ": /L", 180000, null, null, ct); }
            log(ok + (ok == 1 ? " arquivo sobrescrito e apagado." : " arquivos sobrescritos e apagados.") + (bad > 0 ? " " + bad + " mantidos." : "")); log("Cópias em backup, na nuvem ou em pontos de restauração não são alcançadas.");
        }
        /// <summary>Sobrescreve no lugar com dados aleatórios, confere, troca o nome e apaga. Um arquivo que falha antes da gravação fica como estava.</summary>
        internal static void Shred(string file, Action<long> step, CancellationToken ct)
        {
            var a = File.GetAttributes(file); if ((a & FileAttributes.ReparsePoint) != 0 || ((int)a & 0x441000) != 0) throw new Exception("está guardado na nuvem ou é um atalho"); if ((a & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0) File.SetAttributes(file, FileAttributes.Normal);
            using (var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var info = new byte[52]; if (GetFileInformationByHandle(f.SafeFileHandle, info) && BitConverter.ToUInt32(info, 40) > 1) throw new Exception("o mesmo conteúdo é usado por outro arquivo do disco"); long len = f.Length; var b = new byte[1 << 20]; byte[] first = null;
                using (var g = RandomNumberGenerator.Create()) for (long p = 0; p < len;) { ct.ThrowIfCancellationRequested(); g.GetBytes(b); int n = (int)Math.Min(b.Length, len - p); f.Write(b, 0, n); if (first == null) first = b.Take(Math.Min(n, 4096)).ToArray(); p += n; step(n); } f.Flush(true);
                if (first != null) { var c = new byte[first.Length]; f.Position = 0; int k = 0, r; while (k < c.Length && (r = f.Read(c, k, c.Length - k)) > 0) k += r; if (!c.SequenceEqual(first)) throw new Exception("a gravação não foi confirmada"); }
            }
            string dir = Path.GetDirectoryName(file), cur = file; for (int i = 0; i < 3; i++) { string to = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, Math.Min(32, Math.Max(8, Path.GetFileName(file).Length)))); File.Move(cur, to); cur = to; } File.SetLastWriteTimeUtc(cur, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)); File.Delete(cur);
        }

        [StructLayout(LayoutKind.Sequential)] struct MoveData { public IntPtr File; public long Vcn, Lcn; public int Count; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref MoveData i, int il, IntPtr o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool GetDiskFreeSpace(string root, out uint spc, out uint bps, out uint free, out uint total);
        static void Flush(string letter) { using (var h = CreateFile(@"\\.\" + letter + ":", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) if (!h.IsInvalid) FlushFileBuffers(h); }
        /// <summary>
        /// Alcança o que um arquivo comum não alcança: a folga deixada ao Windows e a reserva que o NTFS não entrega.
        /// Usa a função de desfragmentação do Windows para mover pedaços dos arquivos aleatórios para cima dos blocos ainda livres.
        /// Só os arquivos temporários do NetGrid são movidos. Devolve quantos bytes não puderam ser cobertos.
        /// </summary>
        static long Cover(string letter, List<FileStream> files, CancellationToken ct)
        {
            uint spc, bps, a, b; if (!GetDiskFreeSpace(letter + @":\", out spc, out bps, out a, out b)) throw new Win32Exception(); long clus = (long)spc * bps; var src = files.Where(f => f.Length >= clus).Select(f => new KeyValuePair<SafeFileHandle, long>(f.SafeFileHandle, f.Length / clus)).ToList(); System.Collections.BitArray used; using (var v = new Volume(letter)) used = v.Used(); if (used == null) throw new Exception("o Windows não informou o mapa do disco.");
            var gaps = new List<KeyValuePair<long, int>>(); for (int i = 0; i < used.Length; i++) { if (used[i]) continue; int j = i; while (j < used.Length && !used[j] && j - i < 1024) j++; gaps.Add(new KeyValuePair<long, int>(i, j - i)); i = j - 1; }
            if (src.Count == 0) return gaps.Sum(g => (long)g.Value) * clus; int file = 0; long vcn = 0; using (var h = CreateFile(@"\\.\" + letter + ":", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new Win32Exception(); for (int pass = 0; pass < 5 && gaps.Count > 0; pass++)
                {
                    if (pass > 0) { FlushFileBuffers(h); if (ct.WaitHandle.WaitOne(1000)) ct.ThrowIfCancellationRequested(); } var again = new List<KeyValuePair<long, int>>(); var todo = new Stack<KeyValuePair<long, int>>(gaps.AsEnumerable().Reverse()); int bad = 0;
                    while (todo.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested(); var g = todo.Pop(); if (vcn >= src[file].Value) { vcn = 0; file = (file + 1) % src.Count; } int n = (int)Math.Min(g.Value, src[file].Value - vcn), got; if (n < g.Value) todo.Push(new KeyValuePair<long, int>(g.Key + n, g.Value - n));
                        var m = new MoveData { File = src[file].Key.DangerousGetHandle(), Vcn = vcn, Lcn = g.Key, Count = n }; vcn += n; if (DeviceIoControl(h, 0x90074, ref m, Marshal.SizeOf(typeof(MoveData)), IntPtr.Zero, 0, out got, IntPtr.Zero)) { bad = 0; continue; }
                        if (n > 1 && bad < 200) { int k = n / 2; todo.Push(new KeyValuePair<long, int>(g.Key + k, n - k)); todo.Push(new KeyValuePair<long, int>(g.Key, k)); } else { bad++; again.Add(new KeyValuePair<long, int>(g.Key, n)); }
                    }
                    gaps = again;
                }
                FlushFileBuffers(h); GC.KeepAlive(files);
            }
            return gaps.Sum(g => (long)g.Value) * clus;
        }
        /// <summary>Preenche o espaço livre com um arquivo temporário, que o Windows apaga mesmo se o programa for encerrado.</summary>
        internal static void FreeWipe(string letter, Action<string> log, CancellationToken ct)
        {
            // A folga evita parar o Windows por falta de espaço e é o que permite cobrir o resto: com o disco cheio, o NTFS se recusa a mover blocos.
            var d = new DriveInfo(letter); long keep = Math.Min(d.AvailableFreeSpace / 4, Same(Environment.SystemDirectory, letter) ? 1L << 30 : 256L << 20), left = 0, goal = d.AvailableFreeSpace - keep, done = 0; string dir = letter + @":\NetGrid-limpeza-" + Guid.NewGuid().ToString("N").Substring(0, 6); if (goal <= 0) throw new Exception("o disco " + letter + ": está quase cheio."); var rnd = new byte[1 << 22]; using (var g = RandomNumberGenerator.Create()) g.GetBytes(rnd); Directory.CreateDirectory(dir); var open = new List<FileStream>();
            try
            {
                Func<long> room = () => d.AvailableFreeSpace - keep; int n = rnd.Length; while (n >= 4096 && room() >= 4096)
                {
                    var f = new FileStream(Path.Combine(dir, open.Count + ".tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.DeleteOnClose); open.Add(f);
                    for (long k = 0; k < 2L << 30 && n >= 4096 && room() >= 4096; ) { ct.ThrowIfCancellationRequested(); while (n > room() && n >= 4096) n /= 2; if (n < 4096) break; Buffer.BlockCopy(BitConverter.GetBytes(done), 0, rnd, 0, 8); f.Write(rnd, 0, n); f.Flush(true); k += n; done += n; Maintenance.Progress(Math.Min(95, 95.0 * done / Math.Max(1, goal))); }
                }
                Flush(letter);
                left = Cover(letter, open, ct);
            }
            finally { foreach (var f in open) try { f.Dispose(); } catch { } try { Directory.Delete(dir, true); } catch { } }
            if (left > 0) log("Atenção: " + Util.Bytes(left) + " não puderam ser sobrescritos, porque o Windows estava usando essa parte. Repita com os programas fechados."); log(Util.Bytes(done) + " sobrescritos. Nomes de arquivos antigos ainda podem existir no índice do disco, sem o conteúdo.");
        }
    }
}
