using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace NetGrid
{
    /// <summary>
    /// Segurança em duas camadas: o antivírus do Windows, que conhece as assinaturas de malware, e uma inspeção própria
    /// dos lugares onde ameaças se instalam. A inspeção mostra indícios e nunca apaga arquivos.
    /// </summary>
    public static class Threats
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int acc, bool inh, int pid);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder s, ref int n);

        public class Proc { public int Pid; public string Name; public long Private; }
        /// <summary>Processos direto do kernel, com a memória que é só de cada um (sem contar duas vezes a compartilhada).</summary>
        public static List<Proc> Processes()
        {
            int len = 1 << 20, need; IntPtr b = IntPtr.Zero;
            try
            {
                while (true) { b = Marshal.AllocHGlobal(len); int st = NtQuerySystemInformation(5, b, len, out need); if (st == 0) break; Marshal.FreeHGlobal(b); b = IntPtr.Zero; if (st != unchecked((int)0xC0000004)) return new List<Proc>(); len = need + (1 << 18); }
                var l = new List<Proc>(); IntPtr p = b; while (true) { int nl = Marshal.ReadInt16(p, 0x38); IntPtr ns = Marshal.ReadIntPtr(p, 0x40); l.Add(new Proc { Private = Marshal.ReadInt64(p, 8), Name = ns == IntPtr.Zero ? "Ocioso" : Marshal.PtrToStringUni(ns, nl / 2), Pid = (int)Marshal.ReadIntPtr(p, 0x50) }); int nx = Marshal.ReadInt32(p); if (nx == 0) break; p += nx; } return l;
            }
            finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); }
        }
        internal static string ImagePath(int pid) { IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null; try { var s = new StringBuilder(1024); int n = s.Capacity; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : null; } finally { CloseHandle(h); } }
        /// <summary>Processo que responde pelo número mas não aparece na lista do sistema: comportamento típico de rootkit.</summary>
        public static List<int> Hidden(CancellationToken ct)
        {
            Func<HashSet<int>> listed = () => new HashSet<int>(Processes().Select(p => p.Pid)); Func<IEnumerable<int>, List<int>> probe = ids => { var a = listed(); var l = new List<int>(); foreach (int pid in ids) { if (a.Contains(pid)) continue; IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) continue; int c; bool alive = GetExitCodeProcess(h, out c) && c == 259; CloseHandle(h); if (alive) l.Add(pid); } var z = listed(); return l.Where(p => !z.Contains(p)).ToList(); };
            int max = Math.Max(65536, listed().Max() + 4096); var s = probe(Enumerable.Range(1, max / 4).Select(i => i * 4)); for (int i = 0; i < 3 && s.Count > 0; i++) { ct.ThrowIfCancellationRequested(); Thread.Sleep(400); s = probe(s); } return s;
        }

        // ---------- assinaturas digitais ----------
        internal class Sig { public string Status, Who; }
        internal static Dictionary<string, Sig> Signatures(IEnumerable<string> files, CancellationToken ct)
        {
            var res = new Dictionary<string, Sig>(StringComparer.OrdinalIgnoreCase); var all = files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); int parts = Math.Min(4, all.Count / 40 + 1), done = 0; if (all.Count == 0) return res;
            System.Threading.Tasks.Parallel.For(0, parts, k =>
            {
                string i = Path.Combine(Util.Session, "assin" + k + ".txt"), o = i + ".json"; File.WriteAllLines(i, all.Where((x, n) => n % parts == k), new UTF8Encoding(true));
                Util.Run(Util.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"$r=foreach($f in [IO.File]::ReadAllLines('" + i.Replace("'", "''") + "')){$s=Get-AuthenticodeSignature -LiteralPath $f; [pscustomobject]@{p=$f;s=[string]$s.Status;w=[string]$s.SignerCertificate.Subject}}; [IO.File]::WriteAllText('" + o.Replace("'", "''") + "',(ConvertTo-Json @($r) -Compress))\"", 180000, null, null, ct);
                if (File.Exists(o)) foreach (Dictionary<string, object> x in (System.Collections.IEnumerable)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(o))) lock (res) res[(string)x["p"]] = new Sig { Status = (string)x["s"], Who = x["w"] as string }; lock (res) Maintenance.Progress(25 + 55.0 * ++done / parts);
            });
            return res;
        }

        // ---------- inspeção ----------
        public class Entry { public string Where, Name, Cmd, File; public List<RegChange> Undo; public string Task; public bool Driver; }
        static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        internal static bool InWin(string p) { return p.StartsWith(Win + "\\", StringComparison.OrdinalIgnoreCase); }
        internal static bool Loose(string p) { string s = p.ToLowerInvariant(); return s.Contains(@"\appdata\") || s.Contains(@"\temp\") || s.Contains(@"\users\public\") || s.Contains(@"\$recycle.bin\") || s.Contains(@"\downloads\") || Regex.IsMatch(s, @"^[a-z]:\\(programdata\\)?[^\\]+$") || s.Contains(@"\perflogs\"); }
        static readonly string[] Core = "svchost.exe lsass.exe csrss.exe winlogon.exe services.exe smss.exe wininit.exe spoolsv.exe taskhostw.exe dwm.exe conhost.exe dllhost.exe runtimebroker.exe lsm.exe sihost.exe".Split(' ');
        /// <summary>Comandos que escondem código ou baixam e executam algo da internet.</summary>
        public static bool BadCommand(string c)
        {
            if (string.IsNullOrEmpty(c)) return false; string s = c.ToLowerInvariant(); bool ps = s.Contains("powershell") || s.Contains("pwsh");
            return ps && Regex.IsMatch(s, @"\s-(e|en|enc|enco\w*)\s+[a-z0-9+/=]{40,}|downloadstring|downloadfile|frombase64string|\biex\b|invoke-expression") || Regex.IsMatch(s, @"mshta(\.exe)?[""\s]+(https?:|javascript:|vbscript:)|rundll32(\.exe)?[""\s]+javascript:|regsvr32.*\/i:\s*https?:|certutil.*-urlcache|bitsadmin.*\/transfer|(wscript|cscript|mshta)(\.exe)?[""\s].*\\(appdata|temp|users\\public)\\");
        }
        static readonly Regex Note = new Regex(@"(how.{0,4}to.{0,4}(decrypt|recover|restore)|(decrypt|recover|restore|unlock).{0,12}(files|instruct|data)|readme.{0,6}(decrypt|ransom|for.?unlock)|_readme\.txt$|your.?files.?are|ransom.?note|!!!.*read)", RegexOptions.IgnoreCase);
        static readonly HashSet<string> Locked = new HashSet<string>(".locky .wncry .wcry .wannacry .cerber .crypt .crypted .encrypted .locked .lockbit .ryk .conti .djvu .stop .phobos .dharma .makop .medusa .akira .blackcat .royal .hive .cuba .rhysida".Split(' '), StringComparer.OrdinalIgnoreCase);
        public static bool RansomNote(string file) { string e = Path.GetExtension(file).ToLowerInvariant(); return (e == ".txt" || e == ".html" || e == ".hta") && Note.IsMatch(Path.GetFileName(file)); }

        static string Sys(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null; p = p.Trim(); if (p.StartsWith(@"\??\")) p = p.Substring(4); if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Win + p.Substring(11); else if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"syswow64\", StringComparison.OrdinalIgnoreCase)) p = Win + "\\" + p; string t = RegFix.Target(p);
            if (t == null && p.IndexOf('\\') < 0) { string n = p.Trim('"').Split(' ')[0]; foreach (var x in new[] { n, n + ".exe" }) if (File.Exists(Util.Sys(x))) return Util.Sys(x); } return t;
        }
        /// <summary>Programa que hospeda outro (rundll32, wscript…): o que importa é o arquivo passado a ele.</summary>
        static string Inner(string cmd, string exe) { if (exe == null || !Regex.IsMatch(Path.GetFileName(exe), @"^(rundll32|regsvr32|wscript|cscript|mshta|cmd|powershell|pwsh|conhost)\.exe$", RegexOptions.IgnoreCase)) return exe; foreach (Match m in Regex.Matches(Environment.ExpandEnvironmentVariables(cmd), @"[A-Za-z]:\\[^""<>|*?]+?\.(dll|exe|vbs|vbe|js|jse|ps1|bat|cmd|hta|wsf)", RegexOptions.IgnoreCase)) if (!m.Value.Equals(exe, StringComparison.OrdinalIgnoreCase) && File.Exists(m.Value)) return m.Value; return exe; }

        internal static List<Entry> Entries(CancellationToken ct, bool programsOnly = false)
        {
            var l = new List<Entry>(); Action<string, string, string, List<RegChange>, string> add = (w, n, c, u, task) => l.Add(new Entry { Where = w, Name = n, Cmd = c, File = Inner(c, Sys(c)), Undo = u, Task = task });
            foreach (var p in RegFix.RunKeys.SelectMany(x => new[] { x, x + "Once" })) using (var k = RegFix.Open(p)) if (k != null) foreach (var n in k.GetValueNames()) add("Abre com o Windows", n, Convert.ToString(k.GetValue(n)), new List<RegChange> { new RegChange { Path = p, Value = n } }, null);
            foreach (var d in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup }) try { foreach (var f in Directory.GetFiles(Environment.GetFolderPath(d))) { if (f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue; string t = f; if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) try { dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic q = sh.CreateShortcut(f); t = "\"" + q.TargetPath + "\" " + q.Arguments; } catch { } else t = "\"" + f + "\""; add("Pasta Inicializar", Path.GetFileName(f), t, null, null); } } catch { }
            if (programsOnly) return l; string sv = @"HKLM\SYSTEM\CurrentControlSet\Services"; using (var k = RegFix.Open(sv)) if (k != null) foreach (var n in k.GetSubKeyNames()) using (var s = RegFix.Open(sv + "\\" + n)) { if (s == null) continue; int type = Convert.ToInt32(s.GetValue("Type") ?? 0), start = Convert.ToInt32(s.GetValue("Start") ?? 4); if (start == 4 || type == 0) continue; bool drv = (type & 0xF) != 0; string ip = Convert.ToString(s.GetValue("ImagePath")), f = Sys(ip); if (drv && string.IsNullOrEmpty(ip)) f = Path.Combine(Win, @"System32\drivers\" + n + ".sys"); if (!drv && f != null && f.EndsWith("svchost.exe", StringComparison.OrdinalIgnoreCase)) using (var pk = RegFix.Open(sv + "\\" + n + @"\Parameters")) { string dll = pk == null ? null : pk.GetValue("ServiceDll") as string; if (dll != null && File.Exists(dll)) f = dll; } l.Add(new Entry { Where = drv ? "Driver" : "Serviço", Name = n, Cmd = ip, File = f, Driver = drv }); }
            string td = Util.Sys("Tasks"); try { foreach (var f in Directory.GetFiles(td, "*", SearchOption.AllDirectories)) { ct.ThrowIfCancellationRequested(); try { var x = new XmlDocument { XmlResolver = null }; x.Load(f); var en = x.SelectSingleNode("//*[local-name()='Settings']/*[local-name()='Enabled']"); if (en != null && en.InnerText == "false") continue; foreach (XmlNode e in x.SelectNodes("//*[local-name()='Exec']")) { var c = e.SelectSingleNode("*[local-name()='Command']"); var a = e.SelectSingleNode("*[local-name()='Arguments']"); if (c != null) add("Tarefa agendada", f.Substring(td.Length + 1), (c.InnerText.Contains(" ") && !c.InnerText.StartsWith("\"") ? "\"" + c.InnerText + "\"" : c.InnerText) + (a == null ? "" : " " + a.InnerText), null, f.Substring(td.Length)); } } catch (XmlException) { } catch (UnauthorizedAccessException) { } } } catch (UnauthorizedAccessException) { }
            return l;
        }

        /// <summary>Tudo o que inicia sozinho e o que está em execução.</summary>
        public static List<Entry> Everything(CancellationToken ct) { var en = Entries(ct); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); foreach (var p in Processes()) { string f = ImagePath(p.Pid); if (f != null && seen.Add(f)) en.Add(new Entry { Where = "Em execução", Name = Path.GetFileName(f), Cmd = "", File = f }); } return en; }
        public static HashSet<string> Unsigned(IEnumerable<string> files, CancellationToken ct) { return new HashSet<string>(Signatures(files, ct).Where(x => x.Value.Status != "Valid").Select(x => x.Key), StringComparer.OrdinalIgnoreCase); }

        static string Yes(object o) { return o == null ? "" : o.ToString(); }
        public static string AntivirusName() { var o = Util.Wmi("SELECT displayName,productState FROM AntiVirusProduct", @"root\SecurityCenter2").Where(x => ((int)x.D("productState") >> 12 & 1) == 1).Select(x => x.S("displayName")).ToList(); return o.Count == 0 ? null : string.Join(", ", o.Distinct()); }
        static ManagementObject Defender() { return Util.Wmi("SELECT * FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender").FirstOrDefault(); }
        public static string Protection()
        {
            var d = Defender(); string av = AntivirusName(); if (d != null && d.S("RealTimeProtectionEnabled") == "True") { double age = d.D("AntivirusSignatureAge"); return "Proteção em tempo real ligada (Microsoft Defender), definições " + (age < 1 ? "de hoje" : age == 1 ? "de ontem" : "de " + age + " dias atrás") + "."; }
            return av != null ? "Protegido por " + av + ". O exame do Defender pode não estar disponível." : "Atenção: nenhuma proteção em tempo real ativa foi encontrada.";
        }

        public static List<Item> Inspect(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); Action<Sev, string, string, object> add = (s, n, d, tag) => l.Add(new Item { Name = n, Detail = d, Sev = s, Tag = tag, Locked = tag == null, Checked = false, Bytes = 1 });
            log("Conferindo as proteções do Windows"); var df = Defender(); string av = AntivirusName();
            if (df != null && df.S("RealTimeProtectionEnabled") != "True" && (av == null || av.Contains("Defender"))) add(Sev.Crit, "Nenhum antivírus ativo", "A proteção em tempo real está desligada. Ligue em Segurança do Windows.", null); else if (df != null && df.S("RealTimeProtectionEnabled") == "True" && df.D("AntivirusSignatureAge") > 7) add(Sev.Warn, "Antivírus desatualizado", "As definições têm " + df.D("AntivirusSignatureAge") + " dias. Use “Exame antivírus”, que atualiza antes.", null);
            foreach (var x in new[] { "Paths", "Extensions", "Processes" }) using (var k = RegFix.Open(@"HKLM\SOFTWARE\Microsoft\Windows Defender\Exclusions\" + x)) if (k != null) foreach (var n in k.GetValueNames()) { string s = n.TrimEnd('\\').ToLowerInvariant(); if (s.Length <= 2 || s.TrimStart('.') == "exe" || s.TrimStart('.') == "dll" || Loose(n) || Regex.IsMatch(s, @"^[a-z]:\\(users(\\[^\\]+)?|windows|programdata)$")) add(Sev.Warn, "O antivírus ignora: " + n, "Malware costuma criar essa exceção para se esconder. Se ninguém a criou, remova em Segurança do Windows > Exclusões.", null); }
            Maintenance.Progress(5); ct.ThrowIfCancellationRequested(); log("Procurando processos ocultos"); foreach (int pid in Hidden(ct)) add(Sev.Crit, "Processo oculto " + pid, "Responde ao sistema, mas não aparece na lista: indício de rootkit. " + (ImagePath(pid) ?? "Arquivo desconhecido") + ". Use “Exame contra rootkits”.", null);
            Maintenance.Progress(10); log("Conferindo a inicialização do Windows");
            using (var k = RegFix.Open(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon")) if (k != null) { string sh = Yes(k.GetValue("Shell")).Trim(), ui = Yes(k.GetValue("Userinit")).Trim().TrimEnd(','); if (!sh.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) add(Sev.Crit, "Área de trabalho substituída", "O Windows abre: " + sh, new List<RegChange> { new RegChange { Path = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", Value = "Shell", New = "explorer.exe" } }); if (!ui.Equals(Util.Sys("userinit.exe"), StringComparison.OrdinalIgnoreCase) && !ui.Equals("userinit.exe", StringComparison.OrdinalIgnoreCase)) add(Sev.Crit, "Entrada no Windows alterada", "Ao entrar, o Windows executa: " + ui, new List<RegChange> { new RegChange { Path = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", Value = "Userinit", New = Util.Sys("userinit.exe") + "," } }); }
            using (var k = RegFix.Open(@"HKCU\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon")) if (k != null && k.GetValue("Shell") != null) add(Sev.Crit, "Área de trabalho substituída neste usuário", "O Windows abre: " + k.GetValue("Shell"), new List<RegChange> { new RegChange { Path = @"HKCU\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", Value = "Shell" } });
            foreach (var p in new[] { @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows" }) using (var k = RegFix.Open(p)) if (k != null && Yes(k.GetValue("AppInit_DLLs")).Trim() != "" && Yes(k.GetValue("LoadAppInit_DLLs")) == "1") add(Sev.Warn, "Biblioteca carregada em todos os programas", Yes(k.GetValue("AppInit_DLLs")), new List<RegChange> { new RegChange { Path = p, Value = "AppInit_DLLs", New = "" } });
            string ife = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options"; using (var k = RegFix.Open(ife)) if (k != null) foreach (var n in k.GetSubKeyNames()) using (var s = RegFix.Open(ife + "\\" + n)) { string g = s == null ? "" : Yes(s.GetValue("Debugger")).Trim(); if (g != "" && g.IndexOf("vsjitdebugger", StringComparison.OrdinalIgnoreCase) < 0) add(Regex.IsMatch(n, @"^(sethc|utilman|osk|magnify|narrator|displayswitch|atbroker|taskmgr|msmpeng)\.exe$", RegexOptions.IgnoreCase) ? Sev.Crit : Sev.Warn, n + " foi desviado", "Quando é aberto, executa: " + g, new List<RegChange> { new RegChange { Path = ife + "\\" + n, Value = "Debugger" } }); }
            foreach (var c in new[] { "CommandLineEventConsumer", "ActiveScriptEventConsumer" }) foreach (var o in Util.Wmi("SELECT * FROM " + c, @"root\subscription")) add(Sev.Warn, "Gatilho oculto do WMI: " + o.S("Name"), "Executa sozinho: " + (o.S("CommandLineTemplate") + o.S("ExecutablePath") + o.S("ScriptFileName") + (o.S("ScriptText") == "" ? "" : "um script")).Trim() + ". Programas corporativos usam isso, malware também.", null);
            log("Conferindo endereços desviados"); try { var bad = File.ReadAllLines(Util.Sys(@"drivers\etc\hosts")).Select(x => x.Split('#')[0].Trim()).Where(x => x != "").Select(x => Regex.Split(x, @"\s+")).Where(x => x.Length > 1 && !x[1].StartsWith("localhost")).ToList(); var sec = bad.Where(x => Regex.IsMatch(x[1], @"microsoft|windowsupdate|defender|kaspersky|avast|avg\.|eset|bitdefender|malwarebytes|mcafee|norton|virustotal", RegexOptions.IgnoreCase)).ToList(); var pub = bad.Where(x => !Regex.IsMatch(x[0], @"^(0\.0\.0\.0|127\.|::|10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.|f[cd])", RegexOptions.IgnoreCase)).ToList(); if (sec.Count > 0) add(Sev.Warn, "Sites de segurança bloqueados no arquivo hosts", string.Join(", ", sec.Take(5).Select(x => x[1])), null); if (pub.Count > 0) add(Sev.Warn, "Sites desviados para outro servidor", string.Join(", ", pub.Take(5).Select(x => x[1] + " → " + x[0])), null); } catch { }
            using (var k = RegFix.Open(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings")) if (k != null && Yes(k.GetValue("ProxyEnable")) == "1" && !Regex.IsMatch(Yes(k.GetValue("ProxyServer")), "^(http=)?(127|localhost)")) add(Sev.Info, "A navegação passa por um proxy", Yes(k.GetValue("ProxyServer")) + ". Normal em empresas; em casa, confirme quem configurou.", null);
            if (Util.IsAdmin) { var bc = Util.Run(Util.Sys("bcdedit.exe"), "/enum {current}", 10000).Out; if (Regex.IsMatch(bc, @"testsigning\s+(Yes|Sim)", RegexOptions.IgnoreCase)) add(Sev.Warn, "O Windows aceita drivers sem assinatura", "O modo de teste está ligado, e rootkits se aproveitam dele. Desligue se ninguém o usa.", null); }

            Maintenance.Progress(15); ct.ThrowIfCancellationRequested(); log("Procurando sinais de sequestro de dados"); int notes = 0, enc = 0; string ex1 = null, ex2 = null;
            foreach (var d in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures }.Select(Environment.GetFolderPath).Concat(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Path.GetPathRoot(Win) })) { int n = 0; foreach (var f in Maintenance.Files(d, "*", d.Length > 3, ct)) { if (++n > 60000) break; if (RansomNote(f.Name)) { notes++; ex1 = ex1 ?? f.FullName; } else if (Locked.Contains(f.Extension) && Path.GetFileNameWithoutExtension(f.Name).Contains(".")) { enc++; ex2 = ex2 ?? f.FullName; } } }
            if (enc >= 5) add(Sev.Crit, enc + " arquivos parecem sequestrados", "Exemplo: " + ex2 + ". Desligue o computador da rede agora e não pague nem apague nada antes de procurar ajuda.", null); if (notes > 0) add(enc >= 5 ? Sev.Crit : Sev.Warn, notes == 1 ? "Arquivo com nome de aviso de resgate" : notes + " arquivos com nome de aviso de resgate", "Exemplo: " + ex1 + ". Abra a pasta e confira.", null);

            Maintenance.Progress(20); log("Listando programas que iniciam sozinhos"); var en = Everything(ct);
            ct.ThrowIfCancellationRequested(); var files = en.Where(e => e.File != null).Select(e => e.File).ToList(); log("Conferindo a assinatura digital de " + files.Distinct(StringComparer.OrdinalIgnoreCase).Count() + " arquivos"); var sig = Signatures(files, ct); Maintenance.Progress(85); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in en)
            {
                Sig s = null; if (e.File != null) sig.TryGetValue(e.File, out s); string f = e.File, why = null; var sv = Sev.Ok; bool store = f != null && f.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0;
                if (BadCommand(e.Cmd)) { sv = Sev.Crit; why = "o comando esconde código ou baixa algo da internet: " + (e.Cmd.Length > 160 ? e.Cmd.Substring(0, 160) + "…" : e.Cmd); }
                else if (f != null && Core.Contains(Path.GetFileName(f).ToLowerInvariant()) && !InWin(f)) { sv = Sev.Crit; why = "usa o nome de um arquivo do Windows, mas está em outra pasta"; }
                else if (s != null && s.Status == "HashMismatch") { sv = Sev.Crit; why = "o arquivo foi modificado depois de assinado"; }
                else if (f != null && Regex.IsMatch(f, @"\.(pdf|docx?|xlsx?|jpe?g|png|txt|mp4)\.(exe|scr|com|bat|vbs|js)$", RegexOptions.IgnoreCase)) { sv = Sev.Crit; why = "programa disfarçado de documento"; }
                else if (s != null && s.Status == "NotSigned" && e.Driver) { sv = Sev.Warn; why = "driver sem assinatura digital"; }
                else if (s != null && s.Status == "NotSigned" && !store && Loose(f)) { bool hid = false, tmp = f.IndexOf(@"\temp\", StringComparison.OrdinalIgnoreCase) >= 0; try { hid = (File.GetAttributes(f) & FileAttributes.Hidden) != 0; } catch { } sv = hid || tmp ? Sev.Warn : Sev.Info; why = "sem assinatura digital, em pasta onde qualquer programa grava" + (hid ? ", e está oculto" : ""); }
                if (why == null || !seen.Add(f ?? e.Name)) continue; if (f != null && f.Equals(Process.GetCurrentProcess().MainModule.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                add(sv, e.Name, e.Where + ": " + why + (f == null ? "" : ". " + f), (object)e);
            }
            foreach (var i in l) i.Checked = !i.Locked && i.Sev >= Sev.Warn; Maintenance.Progress(100); int cr = l.Count(i => i.Sev == Sev.Crit), wa = l.Count(i => i.Sev == Sev.Warn);
            Maintenance.Found(wa, cr, cr > 0 ? (cr == 1 ? "1 indício grave" : cr + " indícios graves") : wa > 0 ? (wa == 1 ? "1 ponto para conferir" : wa + " pontos para conferir") : "Nenhum indício de ameaça"); return l.OrderByDescending(i => i.Sev).ToList();
        }

        /// <summary>Tratamento reversível: o que inicia sozinho é desligado, com backup, e os arquivos vão para o antivírus decidir.</summary>
        public static void Treat(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            var reg = new List<Item>(); foreach (var i in sel) { var e = i.Tag as Entry; var ch = e == null ? i.Tag as List<RegChange> : e.Undo; if (ch != null) reg.Add(new Item { Name = i.Name, Tag = ch }); } if (reg.Count > 0) RegFix.Fix(reg, "ameaças", null, log, ct);
            int n = 0; foreach (var i in sel) { ct.ThrowIfCancellationRequested(); var e = i.Tag as Entry; if (e == null) continue; if (e.Task != null) { var r = Util.Run(Util.Sys("schtasks.exe"), "/Change /TN \"" + e.Task + "\" /DISABLE", 20000); log(r.Code == 0 ? "Tarefa desativada: " + e.Task + " (pode ser reativada no Agendador de Tarefas)" : "A tarefa não foi desativada: " + (r.Err + r.Out).Trim()); } if (e.File != null && File.Exists(e.File)) { log("Examinando " + e.File); Mp("-Scan -ScanType 3 -File \"" + e.File + "\"", log, ct); } Maintenance.Progress(100.0 * ++n / sel.Count); }
        }

        // ---------- antivírus do Windows ----------
        static string MpExe()
        {
            string plat = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform"); try { var d = Directory.GetDirectories(plat).Where(x => File.Exists(Path.Combine(x, "MpCmdRun.exe"))).OrderByDescending(x => { Version v; return Version.TryParse(Path.GetFileName(x).Split('-')[0], out v) ? v : new Version(0, 0); }).FirstOrDefault(); if (d != null) return Path.Combine(d, "MpCmdRun.exe"); } catch { }
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe"); if (File.Exists(p)) return p; string av = AntivirusName(); throw new Exception("O Microsoft Defender não está disponível." + (av == null ? "" : " Faça o exame pelo " + av + "."));
        }
        internal static bool Mp(string args, Action<string> log, CancellationToken ct)
        {
            bool scan = args.StartsWith("-Scan"); Util.Result r; try { r = Util.Run(MpExe(), args, 0, null, null, ct); } catch (OperationCanceledException) { if (scan) Util.Run(MpExe(), "-Scan -Cancel", 15000); throw; }
            if (r.Code == 0) { log(scan ? "Nenhuma ameaça encontrada." : "Definições atualizadas."); return true; } if (scan && r.Code == 2 && r.Out.IndexOf("0x8", StringComparison.OrdinalIgnoreCase) < 0) { log("O Defender encontrou ameaças ou precisa de uma ação sua. Veja em Segurança do Windows > Histórico de proteção."); return false; }
            string av = AntivirusName(); string o = (r.Out + r.Err).Trim(); throw new Exception("o Defender não concluiu (código " + r.Code + ")." + (av != null && !av.Contains("Defender") ? " Este computador usa " + av + ": faça o exame por ele." : " " + (o.Length > 300 ? o.Substring(o.Length - 300) : o)));
        }
        public static List<Item> ScanOptions(Action<string> log, CancellationToken ct) { return new List<Item> { new Item { Key = "up", Name = "Atualizar as definições antes", Detail = "Baixa as assinaturas mais novas da Microsoft", Checked = true }, new Item { Key = "1", Name = "Exame rápido", Detail = "Memória, inicialização e pastas mais atacadas. De 2 a 15 minutos", Checked = true }, new Item { Key = "2", Name = "Exame completo", Detail = "Todos os arquivos. Pode levar horas", Checked = false } }; }
        public static void Scan(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            var t0 = DateTime.Now; bool clean = true; foreach (var i in sel) { log(i.Key == "up" ? "Atualizando as definições" : i.Name + " em andamento"); try { clean &= Mp(i.Key == "up" ? "-SignatureUpdate" : "-Scan -ScanType " + i.Key, log, ct); } catch (Exception e) { if (i.Key != "up" || e is OperationCanceledException) throw; log("As definições não foram atualizadas; o exame segue com as atuais. " + e.Message); } }
            if (!sel.Any(i => i.Key != "up")) return; int n = 0; var names = Util.Wmi("SELECT ThreatID,ThreatName FROM MSFT_MpThreat", @"root\Microsoft\Windows\Defender").GroupBy(x => x.S("ThreatID")).ToDictionary(g => g.Key, g => g.First().S("ThreatName")); foreach (var x in Util.Wmi("SELECT * FROM MSFT_MpThreatDetection", @"root\Microsoft\Windows\Defender")) { DateTime d; try { d = ManagementDateTimeConverter.ToDateTime(x.S("InitialDetectionTime")); } catch { continue; } if (d < t0) continue; string nm; n++; var res = x["Resources"] as string[]; log((names.TryGetValue(x.S("ThreatID"), out nm) ? nm : "Ameaça " + x.S("ThreatID")) + (res == null ? "" : ": " + string.Join(", ", res.Take(3)))); }
            Maintenance.Found(0, n > 0 ? n : clean ? 0 : 1, n > 0 ? (n == 1 ? "1 ameaça encontrada" : n + " ameaças encontradas") : clean ? "Nenhuma ameaça encontrada" : "Confira o Histórico de proteção");
        }
        public static void Offline(Action<string> log) { MpExe(); var r = Util.Run(Util.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; Start-MpWDOScan\"", 120000); if (r.Code != 0) throw new Exception((r.Err + r.Out).Trim()); log("O computador vai reiniciar para o exame, que leva cerca de 15 minutos."); }
    }
}
