using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace NetGrid
{
    /// <summary>Uma mudança no registro. Value null e Tree = a chave inteira; New null = apagar o valor.</summary>
    public class RegChange { public string Path, Value; public bool Tree; public string New; public int? Num; } // Num = grava como número (DWORD)

    /// <summary>
    /// Reparo conservador do registro: só entradas que apontam para arquivos que não existem mais e associações quebradas
    /// de programas. Nada muda sem um arquivo .reg gravado e conferido antes, com exatamente o que será alterado.
    /// </summary>
    public static class RegFix
    {
        // ---------- acesso ----------
        static RegistryKey Root(string path, out string sub)
        {
            int k = path.IndexOf('\\'); string h = k < 0 ? path : path.Substring(0, k); sub = k < 0 ? "" : path.Substring(k + 1);
            if (h == "HKLM") return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); if (h == "HKCU") return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64); throw new ArgumentException("ramo não permitido: " + h);
        }
        public static RegistryKey Open(string path, bool write = false) { string sub; using (var r = Root(path, out sub)) try { return r.OpenSubKey(sub, write); } catch (System.Security.SecurityException) { return null; } }
        static string Full(string p) { return p.StartsWith(@"HKLM\") ? "HKEY_LOCAL_MACHINE" + p.Substring(4) : "HKEY_CURRENT_USER" + p.Substring(4); }

        // ---------- o arquivo ainda existe? ----------
        static bool Fixed(string p) { try { return p.Length > 3 && p[1] == ':' && p[2] == '\\' && char.IsLetter(p[0]) && new DriveInfo(p.Substring(0, 1)).DriveType == DriveType.Fixed && new DriveInfo(p.Substring(0, 1)).IsReady; } catch { return false; } }
        // File.Exists também diz "não" quando falta permissão; aqui só vale a resposta de que o arquivo não existe.
        static bool There(string p) { try { File.GetAttributes(p); return true; } catch (FileNotFoundException) { return false; } catch (DirectoryNotFoundException) { return false; } catch { return true; } }
        static bool Exists(string p) { if (There(p)) return true; string s = Environment.GetFolderPath(Environment.SpecialFolder.System), w = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86); return p.StartsWith(s, StringComparison.OrdinalIgnoreCase) && There(w + p.Substring(s.Length)); }
        /// <summary>Programa de uma linha de comando. Devolve null quando não há um caminho completo, para nunca adivinhar.</summary>
        public static string Target(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null; string c = Environment.ExpandEnvironmentVariables(cmd).Trim(); if (c.StartsWith("\"")) { int e = c.IndexOf('"', 1); c = e < 0 ? c.Trim('"') : c.Substring(1, e - 1); return Full3(c); }
            if (File.Exists(c)) return Full3(c); for (int i = c.IndexOf(' '); i > 0; i = c.IndexOf(' ', i + 1)) if (File.Exists(c.Substring(0, i))) return Full3(c.Substring(0, i)); else if (File.Exists(c.Substring(0, i) + ".exe")) return Full3(c.Substring(0, i) + ".exe");
            var m = Regex.Match(c, @"^(.+?\.(exe|com|bat|cmd|scr|vbs|js|dll))(?=$|[\s,])", RegexOptions.IgnoreCase); return Full3(m.Success ? m.Groups[1].Value : c);
        }
        static string Full3(string p) { return p.Length > 3 && p[1] == ':' && p[2] == '\\' && p.IndexOfAny(new[] { '<', '>', '|', '*', '?', '%' }) < 0 ? p : null; }
        /// <summary>Só é "sumido" se o caminho é completo, fica num disco interno presente e realmente não existe. Pendrive ou rede ausente não conta, e o que é do próprio Windows fica para o DISM e o SFC.</summary>
        public static bool Gone(string p) { return p != null && Fixed(p) && !p.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) && !Exists(p); }

        // ---------- busca ----------
        const string Cv = @"SOFTWARE\Microsoft\Windows\CurrentVersion\", Wow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\";
        public static readonly string[] RunKeys = { @"HKLM\" + Cv + "Run", @"HKLM\" + Wow + "Run", @"HKCU\" + Cv + "Run" };
        static IEnumerable<string> Subs(string path) { using (var k = Open(path)) return k == null ? new string[0] : k.GetSubKeyNames(); }

        public static List<Item> Find(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); Action<string, string, string, bool, RegChange[]> add = (group, name, detail, on, ch) => l.Add(new Item { Key = group, Name = name, Detail = group + " · " + detail, Checked = on, Tag = ch.ToList(), Bytes = 1 });
            log("Conferindo programas que abrem com o Windows");
            foreach (var p in RunKeys) using (var k = Open(p)) if (k != null) foreach (var n in k.GetValueNames()) { string t = Target(k.GetValue(n) as string); if (Gone(t)) add("Inicialização", n, "não existe mais: " + t, true, new[] { new RegChange { Path = p, Value = n } }); }
            ct.ThrowIfCancellationRequested(); log("Conferindo a lista de programas instalados");
            foreach (var b in new[] { @"HKLM\" + Cv, @"HKLM\" + Wow, @"HKCU\" + Cv }) foreach (var n in Subs(b + "Uninstall"))
                using (var k = Open(b + @"Uninstall\" + n))
                {
                    if (k == null || Convert.ToString(k.GetValue("WindowsInstaller")) == "1" || Convert.ToString(k.GetValue("SystemComponent")) == "1") continue; string un = k.GetValue("UninstallString") as string, dir = k.GetValue("InstallLocation") as string, dn = k.GetValue("DisplayName") as string; if (dn == null || un == null || un.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    string t = Target(un); dir = string.IsNullOrWhiteSpace(dir) ? null : Full3(dir.Trim().Trim('"')); string ico = Target(((k.GetValue("DisplayIcon") as string) ?? "").Split(',')[0]);
                    // Exige que o desinstalador e tudo o mais que a entrada cita tenham sumido.
                    if (Gone(t) && (dir == null || Gone(dir)) && (ico == null || Gone(ico))) add("Programa já removido", dn, "o desinstalador não existe mais", true, new[] { new RegChange { Path = b + @"Uninstall\" + n, Tree = true } });
                }
            ct.ThrowIfCancellationRequested(); log("Conferindo atalhos de execução");
            foreach (var b in new[] { @"HKLM\" + Cv, @"HKLM\" + Wow, @"HKCU\" + Cv }) foreach (var n in Subs(b + "App Paths")) using (var k = Open(b + @"App Paths\" + n)) { string t = k == null ? null : Target(k.GetValue(null) as string); if (Gone(t)) add("Atalho de execução", n, "não existe mais: " + t, true, new[] { new RegChange { Path = b + @"App Paths\" + n, Tree = true } }); }
            foreach (var n in Subs(@"HKCU\Software\Classes\Applications")) using (var k = Open(@"HKCU\Software\Classes\Applications\" + n + @"\shell\open\command")) { string t = k == null ? null : Target(k.GetValue(null) as string); if (Gone(t)) add("Menu “Abrir com”", n, "não existe mais: " + t, true, new[] { new RegChange { Path = @"HKCU\Software\Classes\Applications\" + n, Tree = true } }); }
            ct.ThrowIfCancellationRequested(); log("Conferindo arquivos compartilhados");
            foreach (var b in new[] { @"HKLM\" + Cv, @"HKLM\" + Wow }) using (var k = Open(b + "SharedDLLs")) if (k != null) { var gone = k.GetValueNames().Where(x => Gone(Full3(x))).ToList(); if (gone.Count > 0) add("Arquivos compartilhados", gone.Count == 1 ? "1 registro sem arquivo" : gone.Count + " registros sem arquivo", b.Contains("WOW") ? "programas de 32 bits" : "programas de 64 bits", true, gone.Select(x => new RegChange { Path = b + "SharedDLLs", Value = x }).ToArray()); }
            log("Conferindo como o Windows abre programas");
            Action<string, string, string> assoc = (p, want, what) => { using (var k = Open(p)) { string v = k == null ? null : k.GetValue(null) as string; if (v != want) add("Associação quebrada", what, "valor atual: " + (v ?? "ausente"), true, new[] { new RegChange { Path = p, Value = "", New = want } }); } };
            assoc(@"HKLM\SOFTWARE\Classes\.exe", "exefile", "Tipo dos arquivos .exe"); assoc(@"HKLM\SOFTWARE\Classes\exefile\shell\open\command", "\"%1\" %*", "Abertura de programas .exe"); assoc(@"HKLM\SOFTWARE\Classes\.lnk", "lnkfile", "Tipo dos atalhos"); assoc(@"HKLM\SOFTWARE\Classes\.bat", "batfile", "Tipo dos arquivos .bat"); assoc(@"HKLM\SOFTWARE\Classes\.cmd", "cmdfile", "Tipo dos arquivos .cmd");
            foreach (var x in new[] { ".exe", "exefile" }) { string p = @"HKCU\Software\Classes\" + x + @"\shell\open\command"; using (var k = Open(p)) if (k != null) add("Associação quebrada", "Desvio na abertura de " + x, "programas passam por: " + k.GetValue(null), true, new[] { new RegChange { Path = p, Tree = true } }); }
            // Bloqueios podem ter sido postos por uma empresa ou por malware: ficam desmarcados para o técnico decidir.
            foreach (var h in new[] { "HKCU", "HKLM" }) foreach (var x in new[] { new[] { "System", "DisableTaskMgr", "Gerenciador de Tarefas bloqueado" }, new[] { "System", "DisableRegistryTools", "Editor do Registro bloqueado" }, new[] { "Explorer", "NoFolderOptions", "Opções de Pasta bloqueadas" }, new[] { "Explorer", "NoControlPanel", "Painel de Controle bloqueado" } }) { string p = h + @"\" + Cv + @"Policies\" + x[0]; using (var k = Open(p)) if (k != null && Convert.ToString(k.GetValue(x[1])) == "1") add("Bloqueio do Windows", x[2], "comum depois de malware, mas pode ser regra da empresa", false, new[] { new RegChange { Path = p, Value = x[1] } }); }
            return l.GroupBy(i => i.Name + "|" + i.Detail).Select(g => g.First()).ToList(); // algumas chaves aparecem nas visões de 32 e 64 bits
        }

        // ---------- backup ----------
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetGrid", "Registro"); } }
        /// <summary>A pasta só aceita escrita de administradores: um .reg restaurado como administrador não pode ser adulterado por um programa comum.</summary>
        public static void Secure(string folder)
        {
            var adm = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null); var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null); var usr = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            foreach (var dir in new[] { Path.GetDirectoryName(folder), folder })
            {
                var s = new DirectorySecurity(); s.SetAccessRuleProtection(true, false); s.SetOwner(adm); var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit; foreach (var a in new[] { adm, sys }) s.AddAccessRule(new FileSystemAccessRule(a, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow)); s.AddAccessRule(new FileSystemAccessRule(usr, FileSystemRights.ReadAndExecute, inh, PropagationFlags.None, AccessControlType.Allow));
                if (!Directory.Exists(dir)) { Directory.CreateDirectory(dir, s); continue; } if (!Trusted(dir)) throw new Exception("a pasta de backup " + dir + " foi criada por outro programa. Remova-a e tente de novo; nada foi alterado"); Directory.SetAccessControl(dir, s);
            }
        }
        internal static bool Trusted(string path) { try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false; var o = (SecurityIdentifier)(Directory.Exists(path) ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path)).GetOwner(typeof(SecurityIdentifier)); return o.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || o.IsWellKnown(WellKnownSidType.LocalSystemSid); } catch { return false; } }

        static string Q(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
        static string Raw(RegistryKey k, string name)
        {
            var kind = k.GetValueKind(name); object v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); byte[] b; int t;
            switch (kind) { case RegistryValueKind.String: b = Encoding.Unicode.GetBytes((string)v + "\0"); t = 1; break; case RegistryValueKind.ExpandString: b = Encoding.Unicode.GetBytes((string)v + "\0"); t = 2; break; case RegistryValueKind.Binary: b = (byte[])v; t = 3; break; case RegistryValueKind.DWord: b = BitConverter.GetBytes((int)v); t = 4; break; case RegistryValueKind.MultiString: b = Encoding.Unicode.GetBytes(string.Concat(((string[])v).Select(x => x + "\0")) + "\0"); t = 7; break; case RegistryValueKind.QWord: b = BitConverter.GetBytes((long)v); t = 11; break; case RegistryValueKind.None: b = v as byte[] ?? new byte[0]; t = 0; break; default: throw new Exception("tipo de valor sem suporte em " + name); }
            return (name == "" ? "@" : Q(name)) + "=hex(" + t.ToString("x") + "):" + string.Join(",", b.Select(x => x.ToString("x2")));
        }
        static void Dump(string path, StringBuilder o) { using (var k = Open(path)) { if (k == null) throw new Exception("não foi possível ler " + path); o.Append("[" + Full(path) + "]\r\n"); foreach (var n in k.GetValueNames()) o.Append(Raw(k, n) + "\r\n"); o.Append("\r\n"); foreach (var s in k.GetSubKeyNames()) Dump(path + "\\" + s, o); } }

        /// <summary>Texto .reg que desfaz as mudanças: recria o que será apagado e devolve o valor antigo do que será trocado.</summary>
        public static string Undo(IEnumerable<RegChange> ch)
        {
            var o = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
            foreach (var c in ch) { if (c.Tree) { Dump(c.Path, o); continue; } using (var k = Open(c.Path)) { if (k == null) { o.Append("[-" + Full(c.Path) + "]\r\n\r\n"); continue; } bool had = k.GetValueNames().Contains(c.Value, StringComparer.OrdinalIgnoreCase); o.Append("[" + Full(c.Path) + "]\r\n" + (had ? Raw(k, c.Value) : (c.Value == "" ? "@" : Q(c.Value)) + "=-") + "\r\n\r\n"); } } return o.ToString();
        }
        public static string Backup(IEnumerable<RegChange> ch, string why, string folder = null)
        {
            string text = Undo(ch); if (folder == null) { Secure(Folder); folder = Folder; } string f = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + " " + why + ".reg"); using (var s = new FileStream(f, FileMode.CreateNew)) using (var w = new StreamWriter(s, Encoding.Unicode)) { w.Write(text); w.Flush(); s.Flush(true); }
            if (File.ReadAllText(f, Encoding.Unicode) != text) { File.Delete(f); throw new Exception("o backup não pôde ser conferido; nada foi alterado"); } return f;
        }
        public static void Apply(RegChange c)
        {
            if (c.Tree) { int k = c.Path.LastIndexOf('\\'); if (c.Path.Count(x => x == '\\') < 4) throw new Exception("chave ampla demais: " + c.Path); using (var p = Open(c.Path.Substring(0, k), true)) { if (p == null) throw new UnauthorizedAccessException("sem permissão em " + c.Path); p.DeleteSubKeyTree(c.Path.Substring(k + 1), false); } return; }
            if (c.New == null && c.Num == null) { using (var k = Open(c.Path, true)) { if (k == null) throw new UnauthorizedAccessException("sem permissão em " + c.Path); k.DeleteValue(c.Value, false); } return; }
            string sub; using (var r = Root(c.Path, out sub)) using (var k = r.CreateSubKey(sub)) if (c.Num != null) k.SetValue(c.Value, c.Num.Value, RegistryValueKind.DWord); else k.SetValue(c.Value, c.New);
        }

        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { Fix(sel, "reparo", null, log, ct); }
        public static void Fix(List<Item> sel, string why, string folder, Action<string> log, CancellationToken ct)
        {
            var all = sel.SelectMany(i => (List<RegChange>)i.Tag).ToList(); string f = Backup(all, why, folder); log("Backup salvo e conferido: " + f); int ok = 0, n = 0;
            foreach (var i in sel) { ct.ThrowIfCancellationRequested(); try { foreach (var c in (List<RegChange>)i.Tag) Apply(c); ok++; log("Corrigido: " + i.Name); } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Mantido " + i.Name + ": " + e.Message); } Maintenance.Progress(100.0 * ++n / sel.Count); }
            log(ok + " de " + sel.Count + " itens corrigidos. Para desfazer, use “Restaurar backup do registro”.");
        }

        // ---------- restauração ----------
        public static List<Item> Backups(Action<string> log, CancellationToken ct)
        {
            if (!Directory.Exists(Folder)) return new List<Item>(); return new DirectoryInfo(Folder).GetFiles("*.reg").Where(f => Trusted(f.FullName)).OrderByDescending(f => f.Name).Select(f => { DateTime d; string n = Path.GetFileNameWithoutExtension(f.Name); bool ok = DateTime.TryParseExact(n.Substring(0, Math.Min(19, n.Length)), "yyyy-MM-dd HH-mm-ss", null, System.Globalization.DateTimeStyles.None, out d); return new Item { Key = f.FullName, Name = ok ? "Backup de " + d.ToString("dd/MM/yyyy 'às' HH:mm") : n, Detail = (n.Length > 20 ? "Antes de: " + n.Substring(20) + " · " : "") + Regex.Matches(File.ReadAllText(f.FullName), @"^(@|"")", RegexOptions.Multiline).Count + " valores" }; }).ToList();
        }
        public static void Restore(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            // Do mais novo para o mais antigo, para desfazer na ordem inversa.
            foreach (var i in sel.OrderByDescending(x => x.Key)) { if (!Trusted(i.Key)) throw new Exception("o arquivo de backup não pertence aos administradores e não será usado"); Import(i.Key); log("Restaurado: " + i.Name); } log("O registro voltou ao que era. Reinicie o computador se algum programa estava aberto.");
        }
        public static void Import(string file) { var r = Util.Run(Util.Sys("reg.exe"), "import \"" + file + "\" /reg:64", 60000); if (r.Code != 0) throw new Exception("o Windows recusou o backup: " + (r.Err + r.Out).Trim()); }
    }
}
