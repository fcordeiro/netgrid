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
    /// Compara os drivers do computador com a lista de drivers vulneráveis da Microsoft, que vem dentro do Windows.
    /// Drivers legítimos com falhas conhecidas são usados por invasores para desligar o antivírus.
    /// </summary>
    public static class BadDrivers
    {
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CryptCATAdminAcquireContext2(out IntPtr h, IntPtr sub, string alg, IntPtr pol, int flags);
        [DllImport("wintrust.dll", SetLastError = true)] static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr h, IntPtr file, ref int n, byte[] hash, int flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseContext(IntPtr h, int flags);
        public class Rule { public int Type; public string Name; public Version Min, Max; } // Type 0 = nega pelo nome, 2 = nega nome e versão de certos fabricantes
        public class Policy { public HashSet<string> Hashes = new HashSet<string>(); public List<Rule> Names = new List<Rule>(); public DateTime Date; }
        static string File0 { get { return Util.Sys(@"CodeIntegrity\driversipolicy.p7b"); } }
        static Version Ver(byte[] b, int o) { return new Version(BitConverter.ToUInt16(b, o + 6), BitConverter.ToUInt16(b, o + 4), BitConverter.ToUInt16(b, o + 2), BitConverter.ToUInt16(b, o)); }
        /// <summary>Lê a política binária do Windows. Qualquer incoerência no formato devolve null: melhor não responder do que responder errado.</summary>
        public static Policy Parse(byte[] b)
        {
            Func<int, uint> u = o => BitConverter.ToUInt32(b, o); for (int p = 0; p < Math.Min(512, b.Length - 200); p++)
            {
                if (u(p) < 3 || u(p) > 30 || u(p + 64) != 64 || u(p + 44) < 100 || u(p + 44) > 50000) continue; int n = (int)u(p + 44), at = p + 68 + 4 * (int)Math.Min(100, u(p + 40)); var r = new Policy(); var all = new List<Rule>();
                try
                {
                    for (int i = 0; i < n; i++) { uint t = u(at), len = u(at + 4); if (t > 3 || len > 1000) { all = null; break; } at += 8; string nm = Encoding.Unicode.GetString(b, at, (int)len).TrimEnd('\0'); at += (int)(len + 3 & ~3u) + 4; var min = Ver(b, at); at += 8; uint h = u(at); at += 4; if (h > 64) { all = null; break; } if (h > 0 && t == 0) r.Hashes.Add(BitConverter.ToString(b, at, (int)h)); at += (int)(h + 3 & ~3u); all.Add(new Rule { Type = (int)t, Name = nm, Min = min, Max = h > 0 ? null : new Version(65535, 65535, 65535, 65535) }); } if (all == null || r.Hashes.Count == 0) continue;
                    // As versões máximas ficam numa seção própria, uma por regra, logo depois do marcador 3.
                    for (int q = at; q + 12 * n < b.Length; q += 4) { if (u(q - 4) != 3) continue; bool ok = true; int some = 0; for (int i = 0; i < n && ok; i++) { ok = u(q + 12 * i + 8) == 0 && (all[i].Max != null || u(q + 12 * i) == 0 && u(q + 12 * i + 4) == 0); if (u(q + 12 * i) != 0 || u(q + 12 * i + 4) != 0) some++; } if (!ok || some == 0) continue; for (int i = 0; i < n; i++) if (all[i].Max != null) { var v = Ver(b, q + 12 * i); if (v > new Version(0, 0, 0, 0)) all[i].Max = v; } r.Names = all.Where(x => x.Name != "" && x.Type != 1).ToList(); return r; } return r;
                }
                catch (ArgumentException) { } catch (IndexOutOfRangeException) { }
            } return null;
        }
        public static string[] Hash(string file)
        {
            var r = new List<string>(); using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) foreach (var alg in new[] { "SHA1", "SHA256" }) { IntPtr h; if (!CryptCATAdminAcquireContext2(out h, IntPtr.Zero, alg, IntPtr.Zero, 0)) continue; try { f.Position = 0; int n = 64; var b = new byte[64]; if (CryptCATAdminCalcHashFromFileHandle2(h, f.SafeFileHandle.DangerousGetHandle(), ref n, b, 0)) r.Add(BitConverter.ToString(b, 0, n)); } finally { CryptCATAdminReleaseContext(h, 0); } } return r.ToArray();
        }
        /// <summary>null = não consta; true = arquivo idêntico; false = mesmo nome e versão dentro da faixa bloqueada.</summary>
        public static bool? Match(Policy p, string[] hash, string[] names, Version v) { if (hash.Any(p.Hashes.Contains)) return true; return p.Names.Any(r => names.Any(n => n != null && n.Trim().Equals(r.Name, StringComparison.OrdinalIgnoreCase)) && v >= r.Min && v <= r.Max) ? false : (bool?)null; }
        const string Area = "drivers", Ci = @"HKLM\SYSTEM\CurrentControlSet\Control\CI\Config"; public static int[] Found = { 0, 0 };

        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            if (!File.Exists(File0)) throw new Exception("este Windows não traz a lista de drivers vulneráveis. Instale as atualizações do Windows"); var p = Parse(File.ReadAllBytes(File0)); if (p == null) throw new Exception("a lista de drivers vulneráveis deste Windows está num formato que o NetGrid ainda não conhece"); p.Date = File.GetLastWriteTime(File0);
            var loaded = new HashSet<string>(Latency.Modules().Select(m => m.Path), StringComparer.OrdinalIgnoreCase); var files = new HashSet<string>(loaded.Where(File.Exists), StringComparer.OrdinalIgnoreCase); foreach (var f in Maintenance.Files(Util.Sys("drivers"), "*.sys", false, ct)) files.Add(f.FullName); foreach (var e in Threats.Entries(ct).Where(x => x.Driver && x.File != null && File.Exists(x.File))) files.Add(e.File);
            log("Comparando " + files.Count + " drivers com a lista de " + p.Date.ToString("dd/MM/yyyy")); var l = new List<Item>(); int n = 0; foreach (var f in files) { ct.ThrowIfCancellationRequested(); try { var v = FileVersionInfo.GetVersionInfo(f); var m = Match(p, Hash(f), new[] { v.OriginalFilename, v.InternalName, v.ProductName, v.FileDescription }, new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart)); if (m != null) { bool on = loaded.Contains(f); l.Add(new Item { Name = Path.GetFileName(f) + (on ? ", em uso agora" : ", parado"), Detail = (m == true ? "Este arquivo exato está na lista de bloqueio da Microsoft. " : "O nome e a versão batem com a lista de bloqueio da Microsoft. ") + ((v.FileDescription ?? "") + " " + (v.CompanyName ?? "")).Trim() + ". Atualize ou desinstale o programa que o trouxe. " + f, Sev = m == true ? Sev.Crit : Sev.Warn, Locked = true, Tag = f }); } } catch (IOException) { } catch (UnauthorizedAccessException) { } Maintenance.Progress(100.0 * ++n / files.Count); }
            // Drivers do próprio Windows podem ter o mesmo nome genérico de um bloqueado (monitor.sys). Com a assinatura do Windows válida, a coincidência é descartada.
            var weak = l.Where(i => i.Sev == Sev.Warn).ToList(); if (weak.Count > 0) { var sig = Threats.Signatures(weak.Select(i => (string)i.Tag), ct); foreach (var i in weak) { Threats.Sig s; if (sig.TryGetValue((string)i.Tag, out s) && s.Status == "Valid" && Regex.IsMatch(s.Who ?? "", @"CN=Microsoft Windows(,|$)")) l.Remove(i); } }
            Found = new[] { files.Count - l.Count, files.Count }; var dg = Util.Wmi("SELECT SecurityServicesRunning FROM Win32_DeviceGuard", @"root\Microsoft\Windows\DeviceGuard").FirstOrDefault(); var run = dg == null ? null : dg["SecurityServicesRunning"] as uint[]; bool hvci = run != null && run.Contains(2u); int set = Undo.Int(Ci, "VulnerableDriverBlocklistEnable", -1); bool block = hvci || set == 1;
            l.Insert(0, new Item { Name = l.Count == 0 ? "Nenhum driver vulnerável conhecido" : l.Count == 1 ? "1 driver vulnerável" : l.Count + " drivers vulneráveis", Detail = files.Count + " drivers conferidos contra " + (p.Hashes.Count + p.Names.Count).ToString("N0") + " regras da Microsoft.", Sev = l.Count == 0 ? Sev.Ok : l.Max(i => i.Sev), Locked = true });
            if (block) l.Add(new Item { Name = "O Windows já bloqueia os drivers da lista", Detail = hvci ? "A integridade da memória está ligada." : "A lista de bloqueio está ligada.", Locked = true }); else l.Add(new Item { Name = "Ligar o bloqueio de drivers vulneráveis", Detail = (set == 0 ? "Está desligado neste computador. " : "Não está ligado de forma explícita neste computador. ") + "Impede que esses drivers sejam carregados. Um programa antigo de hardware pode parar de abrir. Vale depois de reiniciar", Sev = Sev.Warn, Key = "on" }); l.AddRange(Undo.Items(Area)); return l;
        }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { Undo.Run(Area, sel, log, ct, i => new[] { Undo.Dword(Area, "bloqueio de drivers vulneráveis", Ci, "VulnerableDriverBlocklistEnable", 1) }); log("Reinicie o computador para valer."); }
    }

    /// <summary>Tudo o que o Windows carrega sem ninguém pedir, com a assinatura de cada arquivo.</summary>
    public static class AutoStart
    {
        const string Area = "início"; public static volatile List<Bar> Bars = new List<Bar>(); class Row { public string Where, Name, File, Cmd; public Func<Step> Off; }
        static string Clsid(string id) { foreach (var b in new[] { @"HKLM\SOFTWARE\Classes\CLSID\", @"HKCU\Software\Classes\CLSID\", @"HKLM\SOFTWARE\Classes\WOW6432Node\CLSID\" }) { string s = Undo.Text(b + id + @"\InprocServer32", ""); if (s != "") return Environment.ExpandEnvironmentVariables(s).Trim('"'); } return null; }
        static IEnumerable<Row> Shell()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); string bl = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked"; var keys = new List<string> { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers" }; foreach (var r in new[] { @"HKLM\SOFTWARE\Classes\", @"HKCU\Software\Classes\" }) foreach (var c in new[] { "*", "Directory", @"Directory\Background", "Folder", "AllFilesystemObjects", "Drive" }) keys.Add(r + c + @"\shellex\ContextMenuHandlers");
            foreach (var p in keys) using (var k = RegFix.Open(p)) if (k != null) foreach (var n in k.GetSubKeyNames()) { string id = Undo.Text(p + "\\" + n, "").Trim(); if (!id.StartsWith("{")) id = n.Trim(); Guid g; if (!Guid.TryParse(id, out g) || !seen.Add(id)) continue; string f = Clsid(id); if (f == null || Undo.Text(bl, id) != "" || Has(bl, id)) continue; string nm = n.Trim().StartsWith("{") ? Path.GetFileName(f) : n.Trim(); yield return new Row { Where = p.Contains("Overlay") ? "Ícones das pastas" : "Menu do botão direito", Name = nm, File = File.Exists(f) ? f : null, Cmd = f, Off = () => new Step { Area = Area, Name = nm + " (extensão do Explorador)", Exe = "reg.exe", Args = "add \"" + bl + "\" /v \"" + id + "\" /t REG_SZ /d \"NetGrid\" /f /reg:64", BackExe = "reg.exe", BackArgs = "delete \"" + bl + "\" /v \"" + id + "\" /f /reg:64" } }; }
        }
        static bool Has(string path, string v) { using (var k = RegFix.Open(path)) return k != null && k.GetValueNames().Contains(v, StringComparer.OrdinalIgnoreCase); }
        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            log("Reunindo tudo o que carrega sozinho"); var rows = new List<Row>(); foreach (var p in Boot.All().Where(x => x.On && !x.Store)) { var q = p; rows.Add(new Row { Where = p.Where, Name = p.Name, File = p.File, Cmd = p.Cmd, Off = () => Boot.Off(Area, q.Name, q) }); }
            foreach (var e in Threats.Entries(ct).Where(x => x.Where == "Serviço" || x.Where == "Driver" || x.Where == "Tarefa agendada")) { var q = e; Func<Step> off = null; if (e.Where == "Serviço") { string k = @"HKLM\SYSTEM\CurrentControlSet\Services\" + e.Name; if (Undo.Int(k, "Start") != 2) continue; bool late = Undo.Int(k, "DelayedAutostart", 0) == 1; off = () => new Step { Area = Area, Name = q.Name + " (serviço)", Exe = "sc.exe", Args = "config \"" + q.Name + "\" start= demand", BackExe = "sc.exe", BackArgs = "config \"" + q.Name + "\" start= " + (late ? "delayed-auto" : "auto") }; } else if (e.Where == "Tarefa agendada") off = () => new Step { Area = Area, Name = q.Name + " (tarefa)", Exe = "schtasks.exe", Args = "/Change /TN \"" + q.Task + "\" /DISABLE", BackExe = "schtasks.exe", BackArgs = "/Change /TN \"" + q.Task + "\" /ENABLE" }; else if (Undo.Int(@"HKLM\SYSTEM\CurrentControlSet\Services\" + e.Name, "Start") > 2) continue; rows.Add(new Row { Where = e.Where, Name = e.Name, File = e.File, Cmd = e.Cmd, Off = off }); }
            rows.AddRange(Shell()); Maintenance.Progress(20); ct.ThrowIfCancellationRequested(); var files = rows.Where(r => r.File != null).Select(r => r.File).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); log("Conferindo a assinatura digital de " + files.Count + " arquivos"); var sig = Threats.Signatures(files, ct); var l = new List<Item>(); int ms = 0; var by = new Dictionary<string, int[]>();
            foreach (var r in rows)
            {
                Threats.Sig s = null; if (r.File != null) sig.TryGetValue(r.File, out s); bool ok = s != null && s.Status == "Valid"; string who = ok ? Guard.Signer(s.Who) : ""; int[] c; if (!by.TryGetValue(r.Where, out c)) by[r.Where] = c = new int[3]; c[0]++; if (ok && who.StartsWith("Microsoft")) { ms++; continue; } c[1]++; bool none = r.File == null, store = !none && r.File.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0; if (!ok && !store) c[2]++;
                l.Add(new Item { Name = r.Name, Detail = r.Where + " · " + (none ? "arquivo não encontrado: " + (r.Cmd.Length > 120 ? r.Cmd.Substring(0, 120) + "…" : r.Cmd) : ok ? who : store ? "aplicativo da Loja" : s != null && s.Status == "HashMismatch" ? "modificado depois de assinado" : "sem assinatura digital") + (none ? "" : " · " + r.File), Sev = s != null && s.Status == "HashMismatch" ? Sev.Crit : ok || store ? Sev.Ok : none ? Sev.Info : r.Where == "Driver" || Threats.Loose(r.File) ? Sev.Warn : Sev.Info, Locked = r.Off == null, Tag = r.Off });
            }
            Bars = by.OrderByDescending(x => x.Value[1]).Select(x => new Bar { Name = x.Key, Value = x.Value[1], Text = x.Value[1] + " de outros", Sub = x.Value[2] > 0 ? x.Value[2] + " sem assinatura" : "de " + x.Value[0] + " no total", Sev = x.Value[2] > 0 ? Sev.Info : Sev.Ok }).ToList(); l = l.OrderByDescending(i => i.Sev).ThenBy(i => i.Detail).ToList(); l.Insert(0, new Item { Name = l.Count + " itens de outros fabricantes", Detail = "Outros " + ms + " são da Microsoft e foram omitidos. Sem assinatura não significa vírus: programas pequenos costumam não ter. Marque só o que você reconhece e não precisa.", Locked = true }); l.AddRange(Undo.Items(Area)); Maintenance.Progress(100); return l;
        }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { Undo.Run(Area, sel, log, ct, i => new[] { ((Func<Step>)i.Tag)() }); log("Vale a partir da próxima vez que o Windows iniciar. Nada foi desinstalado."); }
    }
}
