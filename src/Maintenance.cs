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
    public class Item { public string Key, Name, Detail; public bool Checked; public object Tag; }

    public class Tool
    {
        public string Group, Name, What, Button, Confirm; public bool Admin, Restart;
        public Func<Action<string>, CancellationToken, List<Item>> List; // null = sem seleção
        public Action<List<Item>, Action<string>, CancellationToken> Run;
        public Func<string> Status;
    }

    public static class Maintenance
    {
        // ---------- memória ----------
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref int info, int len);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, int acc, out IntPtr tok);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string sys, string name, out long luid);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TokPriv { public int Count; public long Luid; public int Attr; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr tok, bool dis, ref TokPriv n, int len, IntPtr a, IntPtr b);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static double FreeMb() { var m = new SystemInfo.MemStatus(); SystemInfo.GlobalMemoryStatusEx(m); return m.AvailPhys / 1048576.0; }
        static void FreeMemory(Action<string> log)
        {
            double a = FreeMb(); int n = 0;
            foreach (var p in Process.GetProcesses()) try { if (p.Id > 4 && EmptyWorkingSet(p.Handle)) n++; } catch { } finally { p.Dispose(); }
            IntPtr t; long id; if (OpenProcessToken(Process.GetCurrentProcess().Handle, 0x28, out t)) { if (LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", out id)) { var tp = new TokPriv { Count = 1, Luid = id, Attr = 2 }; AdjustTokenPrivileges(t, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero); } CloseHandle(t); }
            int cmd = 4; int st = NtSetSystemInformation(80, ref cmd, 4); Thread.Sleep(600); double b = FreeMb();
            log(n + " programas devolveram memória ociosa." + (st == 0 ? " Cache em espera limpo." : "")); log(string.Format("Memória livre: {0:0} MB antes, {1:0} MB agora.", a, b));
        }

        // ---------- limpeza ----------
        [StructLayout(LayoutKind.Sequential)] struct RbInfo { public int Size; public long Bytes, Items; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref RbInfo i);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr h, string root, int flags);

        class Target { public List<string> Dirs = new List<string>(); public string Pattern = "*"; public int MinHours; public bool Recycle, Wu; public bool? Work; }
        static bool Link(string d) { try { return (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

        /// <summary>Percorre arquivos sem nunca atravessar junções ou links, para não sair da pasta-alvo.</summary>
        static IEnumerable<FileInfo> Files(string dir, string pat, bool rec, CancellationToken ct)
        {
            var st = new Stack<string>(); if (Directory.Exists(dir) && !Link(dir)) st.Push(dir);
            while (st.Count > 0)
            {
                ct.ThrowIfCancellationRequested(); string d = st.Pop(); FileInfo[] fs = null; string[] ds = null;
                try { fs = new DirectoryInfo(d).GetFiles(pat); if (rec) ds = Directory.GetDirectories(d); } catch { }
                if (fs != null) foreach (var f in fs) yield return f; if (ds != null) foreach (var s in ds) if (!Link(s)) st.Push(s);
            }
        }
        static readonly HashSet<string> WorkExt = new HashSet<string>(".doc .docx .xls .xlsx .ppt .pptx .odt .ods .pdf .psd .ai .cdr .blend .step .stp .stl .3mf .dwg .dxf .skp .f3d .sldprt .prproj .aep .mp4 .mov .wav .flac .raw .cr2 .nef .kdbx .pst .pem .key .pfx .p12".Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Programas também guardam trabalho em Temp (recuperação, projetos, repositórios). Cada item de primeiro nível é
        /// classificado inteiro: basta um arquivo de trabalho dentro para a pasta toda sair da limpeza padrão.
        /// </summary>
        static IEnumerable<FileInfo> TargetFiles(Target t, CancellationToken ct)
        {
            foreach (var d in t.Dirs)
            {
                if (t.Work == null) { foreach (var f in Files(d, t.Pattern, t.Pattern == "*", ct)) yield return f; continue; }
                foreach (var f in Files(d, "*", false, ct)) if (WorkExt.Contains(f.Extension) == t.Work) yield return f;
                string[] subs = new string[0]; try { if (!Link(d)) subs = Directory.GetDirectories(d); } catch { }
                foreach (var sub in subs)
                {
                    var all = Files(sub, "*", true, ct).ToList(); bool work = all.Any(f => WorkExt.Contains(f.Extension) || f.FullName.IndexOf(@"\.git\", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (work == t.Work) foreach (var f in all) yield return f;
                }
            }
        }
        static bool Old(FileInfo f, int h) { if (h == 0) return true; try { var lim = DateTime.UtcNow.AddHours(-h); return f.LastWriteTimeUtc < lim && f.CreationTimeUtc < lim; } catch { return false; } }

        static List<string> Profiles()
        {
            string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); if (!Util.IsAdmin) return new List<string> { me };
            try { return Directory.GetDirectories(Path.GetDirectoryName(me)).Where(d => !Link(d) && Directory.Exists(Path.Combine(d, @"AppData\Local"))).ToList(); } catch { return new List<string> { me }; }
        }

        static List<Item> CleanupList(Action<string> log, CancellationToken ct)
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); var loc = Profiles().Select(p => Path.Combine(p, @"AppData\Local")).ToList(); bool adm = Util.IsAdmin;
            Func<string, List<string>> each = sub => loc.Select(l => Path.Combine(l, sub)).Where(Directory.Exists).ToList();
            Func<string, string[], List<string>> prof = (root, subs) => loc.Select(l => Path.Combine(l, root)).Where(Directory.Exists).SelectMany(r => { try { return Directory.GetDirectories(r); } catch { return new string[0]; } }).SelectMany(p => subs.Select(s => Path.Combine(p, s))).Where(Directory.Exists).ToList();
            var caches = new[] { "Cache", "Code Cache", "GPUCache" }; var l2 = new List<Item>();
            Action<string, string, Target, bool> add = (n, d, t, on) => l2.Add(new Item { Name = n, Detail = d, Tag = t, Checked = on });
            add("Arquivos temporários dos programas", "Sobras com mais de 24 horas", new Target { Dirs = each("Temp"), MinHours = 24, Work = false }, true);
            add("Temporários que parecem trabalho", "Têm documentos, projetos, modelos 3D ou mídia dentro. Confirme com o cliente antes de marcar", new Target { Dirs = each("Temp"), MinHours = 24, Work = true }, false);
            if (adm) add("Arquivos temporários do Windows", "Sobras com mais de 24 horas", new Target { Dirs = { Path.Combine(win, "Temp") }, MinHours = 24 }, true);
            if (adm) add("Downloads antigos do Windows Update", "O Windows baixa de novo o que precisar", new Target { Dirs = { Path.Combine(win, @"SoftwareDistribution\Download") }, Wu = true }, true);
            add("Relatórios de erros", "Registros de falhas já ocorridas", new Target { Dirs = each(@"Microsoft\Windows\WER").Concat(each("CrashDumps")).Concat(adm ? new[] { Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"), Path.Combine(win, "Minidump") } : new string[0]).ToList() }, true);
            add("Cache do Chrome, Edge e Brave", "Não apaga senhas, histórico nem favoritos", new Target { Dirs = prof(@"Google\Chrome\User Data", caches).Concat(prof(@"Microsoft\Edge\User Data", caches)).Concat(prof(@"BraveSoftware\Brave-Browser\User Data", caches)).ToList() }, false);
            add("Cache do Firefox", "Não apaga senhas, histórico nem favoritos", new Target { Dirs = prof(@"Mozilla\Firefox\Profiles", new[] { "cache2" }) }, false);
            add("Cache de sombreadores (DirectX)", "Jogos recriam na próxima abertura", new Target { Dirs = each("D3DSCache") }, false);
            add("Miniaturas de imagens", "O Windows recria ao abrir as pastas", new Target { Dirs = each(@"Microsoft\Windows\Explorer"), Pattern = "thumbcache_*.db" }, false);
            add("Lixeira", "Confirme com o cliente: não dá para recuperar depois", new Target { Recycle = true }, false);
            foreach (var i in l2.ToList())
            {
                var t = (Target)i.Tag; long b = 0; log("Medindo: " + i.Name);
                if (t.Recycle) { var q = new RbInfo { Size = Marshal.SizeOf(typeof(RbInfo)) }; if (SHQueryRecycleBin(null, ref q) == 0) b = q.Bytes; }
                else foreach (var f in TargetFiles(t, ct)) if (Old(f, t.MinHours)) try { b += f.Length; } catch { }
                if (b == 0) l2.Remove(i); else i.Detail = Util.Bytes(b) + " · " + i.Detail;
            }
            return l2;
        }

        static void Cleanup(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            long total = 0;
            foreach (var i in sel)
            {
                var t = (Target)i.Tag; long b = 0; int busy = 0;
                if (t.Recycle) { var q = new RbInfo { Size = Marshal.SizeOf(typeof(RbInfo)) }; SHQueryRecycleBin(null, ref q); if (SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0) b = q.Bytes; }
                else
                {
                    if (t.Wu) Util.Run(Util.Sys("net.exe"), "stop wuauserv /y", 40000);
                    try { foreach (var f in TargetFiles(t, ct).ToList()) { ct.ThrowIfCancellationRequested(); if (!Old(f, t.MinHours)) continue; try { long n = f.Length; if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); b += n; } catch { busy++; } } }
                    finally { if (t.Wu) Util.Run(Util.Sys("net.exe"), "start wuauserv", 40000); }
                }
                total += b; log(i.Name + ": " + Util.Bytes(b) + " liberados" + (busy > 0 ? " (" + busy + " arquivos em uso foram mantidos)" : ""));
            }
            log("Total liberado: " + Util.Bytes(total));
        }

        // ---------- comandos ----------
        static readonly Regex Ansi = new Regex(@"\x1B\[[0-9;?]*[A-Za-z]");
        static readonly Regex Percent = new Regex(@"\d\s?%");
        static void Cmd(string exe, string args, Action<string> log, CancellationToken ct, Encoding enc = null)
        {
            string last = null; var pct = new Stopwatch(); log("> " + Path.GetFileName(exe) + " " + args);
            var r = Util.Run(exe, args, 0, enc, s => { s = Ansi.Replace(s.Replace("\0", ""), ""); int k = s.LastIndexOf('\r'); if (k >= 0) s = s.Substring(k + 1); s = s.Trim(); if (s.Length <= 2 || s == last) return; if (Percent.IsMatch(s) && !s.Contains("100")) { if (pct.IsRunning && pct.ElapsedMilliseconds < 5000) return; pct.Restart(); } last = s; log(s); }, ct);
            if (r.Err.Trim() != "") log(r.Err.Trim()); if (r.Code != 0) throw new Exception("O comando terminou com o código " + r.Code + " (0x" + r.Code.ToString("X") + ").");
        }
        static string S(string e) { return Util.Sys(e); }

        // ---------- winget ----------
        static string Winget() { string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"); return File.Exists(p) ? p : null; }
        public static List<Item> ParseWinget(string text)
        {
            var res = new List<Item>(); var lines = Ansi.Replace(text, "").Split('\n').Select(x => { x = x.TrimEnd('\r', ' '); int k = x.LastIndexOf('\r'); return k >= 0 ? x.Substring(k + 1) : x; }).ToList(); int[] c = null;
            for (int i = 0; i < lines.Count; i++)
            {
                // O cabeçalho muda com o idioma; a linha de traços logo abaixo dele, não.
                if (i + 1 < lines.Count && Regex.IsMatch(lines[i + 1], "^-{20,}$")) { c = Regex.Matches(lines[i], @"\S+(?: \S+)*?(?=\s{1,}|$)").Cast<Match>().Select(m => m.Index).ToArray(); if (c.Length != 5 && c.Length != 4) c = null; i++; continue; }
                if (c == null) continue; if (lines[i].Length <= c[3]) { c = null; continue; }
                Func<int, string> col = k => { string l = lines[i]; int a = c[k], b = k + 1 < c.Length ? c[k + 1] : l.Length; return a >= l.Length ? "" : l.Substring(a, Math.Min(b, l.Length) - a).Trim(); };
                string id = col(1); if (id == "" || id.Contains(" ") || col(3) == "") continue;
                res.Add(new Item { Key = id, Name = col(0), Detail = col(2) + " → " + col(3), Checked = true });
            }
            return res;
        }
        static List<Item> WingetList(Action<string> log, CancellationToken ct)
        {
            string w = Winget(); if (w == null) throw new Exception("O winget não está neste Windows. Instale o “Instalador de Aplicativo” pela Microsoft Store.");
            log("Procurando atualizações…"); var r = Util.Run(w, "upgrade --accept-source-agreements --disable-interactivity", 120000, Encoding.UTF8, null, ct); var l = ParseWinget(r.Out); if (l.Count == 0 && r.Code != 0 && r.Code != unchecked((int)0x8A15002B)) throw new Exception("O winget falhou: " + Ansi.Replace(r.Out + r.Err, "").Trim()); return l;
        }
        const int NeedsUser = unchecked((int)0x8A15007D); // pacote do usuário recusado em contexto de administrador
        static void WingetOne(string args, Action<string> log, CancellationToken ct)
        {
            log("> winget " + args); int code; string text;
            var r = Util.Run(Winget(), args, 0, Encoding.UTF8, null, ct); code = r.Code; text = r.Out;
            if (code == NeedsUser && Util.IsAdmin) { log("Este programa pertence ao usuário: repetindo sem administrador."); code = Unelevated.Run("winget " + args, ct, out text); }
            string prev = null; foreach (var l in Ansi.Replace(text, "").Split('\n').Select(x => x.TrimEnd('\r').Split('\r').Last().Trim())) if (l.Length > 2 && l != prev && !Percent.IsMatch(l) && l.IndexOfAny(new[] { '█', '▒' }) < 0) { prev = l; log(l); }
            if (code != 0) throw new Exception("o winget terminou com o código 0x" + code.ToString("X") + ".");
        }
        static void WingetRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            int ok = 0; foreach (var i in sel) { log("Atualizando " + i.Name); try { bool cut = i.Key.EndsWith("…"); WingetOne("upgrade --id \"" + i.Key.TrimEnd('…') + "\"" + (cut ? "" : " --exact") + " --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", log, ct); ok++; } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Não atualizou " + i.Name + ": " + e.Message); } }
            log(ok + " de " + sel.Count + " programas atualizados.");
        }

        // ---------- drivers ----------
        static List<Item> DriverList(Action<string> log, CancellationToken ct)
        {
            log("Consultando o Windows Update. Pode levar alguns minutos…"); dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")); dynamic q = s.CreateUpdateSearcher(); var l = new List<Item>();
            dynamic job = q.Search("IsInstalled=0 and Type='Driver' and IsHidden=0"); foreach (dynamic u in job.Updates) { string d = ""; try { d = ((DateTime)u.DriverVerDate).ToString("dd/MM/yyyy") + " · " + u.DriverClass; } catch { } l.Add(new Item { Name = u.Title, Detail = d, Tag = u, Checked = true }); }
            return l;
        }
        static void DriverRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")); int ok = 0; bool reboot = false;
            foreach (var i in sel)
            {
                ct.ThrowIfCancellationRequested(); dynamic c = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")); dynamic u = i.Tag; if (!u.EulaAccepted) u.AcceptEula(); c.Add(u);
                try { log("Baixando " + i.Name); dynamic d = s.CreateUpdateDownloader(); d.Updates = c; d.Download(); ct.ThrowIfCancellationRequested(); log("Instalando " + i.Name); dynamic n = s.CreateUpdateInstaller(); n.Updates = c; dynamic r = n.Install(); int code = r.ResultCode; if (code == 2 || code == 3) ok++; else log("Resultado " + code + " para " + i.Name); reboot |= (bool)r.RebootRequired; } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Falhou: " + e.Message); }
            }
            log(ok + " de " + sel.Count + " drivers instalados." + (reboot ? " Reinicie o computador para concluir." : ""));
        }

        // ---------- discos ----------
        static List<Item> Volumes() { return SystemInfo.Disks().Select(d => new Item { Key = d.Letter, Name = "Disco " + d.Letter + ": " + d.Label, Detail = d.Media + " · " + (d.Health == "Com falha" || d.Health == "Em alerta" ? "saúde " + d.Health.ToLower() + ", não otimize" : d.Media == "SSD" ? "será feito TRIM, sem desfragmentar" : d.Media == "HD mecânico" ? "será desfragmentado" : "o Windows escolhe o método"), Checked = d.Health == "Saudável", Tag = d }).ToList(); }
        public static string TrimStatus()
        {
            var o = Util.Run(S("fsutil.exe"), "behavior query DisableDeleteNotify", 8000).Out; var m = Regex.Match(o, @"NTFS DisableDeleteNotify\s*=\s*(\d)"); if (!m.Success) m = Regex.Match(o, @"DisableDeleteNotify\s*=\s*(\d)");
            return !m.Success ? "Situação: não foi possível consultar" : m.Groups[1].Value == "0" ? "Situação: TRIM já está ativado" : "Situação: TRIM está desativado";
        }

        public static List<Tool> Tools()
        {
            return new List<Tool> {
                new Tool { Group = "Limpeza", Name = "Liberar memória", What = "Pede aos programas que devolvam a memória ociosa e limpa o cache em espera. O alívio é temporário: se a memória enche sempre, o caminho é fechar programas ou ampliar a RAM.", Button = "Liberar memória", Admin = true, Run = (s, l, c) => FreeMemory(l) },
                new Tool { Group = "Limpeza", Name = "Limpeza de disco", What = "Apaga arquivos descartáveis. Documentos, fotos e a pasta Downloads não são tocados.", Button = "Limpar selecionados", Confirm = "Os arquivos selecionados serão apagados definitivamente, sem passar pela Lixeira.", List = CleanupList, Run = Cleanup },
                new Tool { Group = "Limpeza", Name = "Limpeza profunda do Windows", What = "Remove versões antigas de componentes guardadas depois das atualizações. Pode levar de 5 a 30 minutos.", Button = "Iniciar limpeza profunda", Confirm = "Versões substituídas dos componentes serão removidas. Não desligue o computador durante o processo.", Admin = true, Run = (s, l, c) => Cmd(S("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", l, c) },
                new Tool { Group = "Discos", Name = "Otimizar ou desfragmentar", What = "Usa o otimizador do Windows, que escolhe o método certo: desfragmenta HD e envia TRIM ao SSD. SSD nunca é desfragmentado à força.", Button = "Otimizar selecionados", Confirm = "Em um HD grande isso pode levar horas. O computador pode ser usado, mas ficará mais lento.", Admin = true, List = (l, c) => Volumes(), Run = (s, l, c) => { foreach (var i in s) Cmd(S("defrag.exe"), i.Key + ": /O /U", l, c); } },
                new Tool { Group = "Discos", Name = "Ativar TRIM", What = "O TRIM avisa o SSD quais blocos estão livres e mantém a velocidade de gravação.", Button = "Ativar TRIM", Admin = true, Status = TrimStatus, Run = (s, l, c) => { Cmd(S("fsutil.exe"), "behavior set DisableDeleteNotify 0", l, c); l(TrimStatus()); } },
                new Tool { Group = "Discos", Name = "Verificar erros no disco", What = "Examina o disco do Windows com o sistema em uso. Problemas simples são corrigidos na hora.", Button = "Verificar disco", Admin = true, Run = (s, l, c) => Cmd(S("chkdsk.exe"), Environment.SystemDirectory.Substring(0, 2) + " /scan", l, c, Encoding.Default) },
                new Tool { Group = "Atualizações", Name = "Atualizar programas", What = "Procura versões novas dos programas instalados, usando o winget da Microsoft.", Button = "Atualizar selecionados", Confirm = "Os programas selecionados serão atualizados e as licenças deles aceitas em nome do cliente. Salve os trabalhos abertos: alguns programas podem fechar.", List = WingetList, Run = WingetRun },
                new Tool { Group = "Atualizações", Name = "Atualizar drivers", What = "Procura drivers homologados no Windows Update. Sites de terceiros não são usados.", Button = "Instalar selecionados", Confirm = "A tela pode piscar e a rede pode cair por instantes. Crie um ponto de restauração antes.", Admin = true, List = DriverList, Run = DriverRun },
                new Tool { Group = "Rede", Name = "Limpar cache de DNS", What = "Resolve sites que não abrem depois de mudarem de endereço.", Button = "Limpar cache", Run = (s, l, c) => Cmd(S("ipconfig.exe"), "/flushdns", l, c) },
                new Tool { Group = "Rede", Name = "Renovar endereço IP", What = "Pede um novo endereço ao roteador.", Button = "Renovar IP", Confirm = "A conexão cai por alguns segundos.", Admin = true, Run = (s, l, c) => { Util.Run(S("ipconfig.exe"), "/release", 30000); Cmd(S("ipconfig.exe"), "/renew", l, c); } },
                new Tool { Group = "Rede", Name = "Restaurar ajuste automático do TCP", What = "Devolve ao padrão a janela de recepção do Windows, que alguns “otimizadores” desativam.", Button = "Restaurar", Admin = true, Run = (s, l, c) => Cmd(S("netsh.exe"), "interface tcp set global autotuninglevel=normal", l, c) },
                new Tool { Group = "Rede", Name = "Redefinir a rede", What = "Restaura Winsock e TCP/IP ao estado original. Use quando nada mais resolver.", Button = "Redefinir rede", Confirm = "IP fixo, se houver, será perdido, e algumas VPNs precisarão ser reinstaladas. Anote as configurações. É preciso reiniciar depois.", Admin = true, Run = (s, l, c) => { Cmd(S("netsh.exe"), "winsock reset", l, c); try { Cmd(S("netsh.exe"), "int ip reset", l, c); } catch (OperationCanceledException) { throw; } catch (Exception e) { l("O TCP/IP retornou um aviso, comum neste comando: " + e.Message); } l("Reinicie o computador para concluir."); } },
                new Tool { Group = "Windows", Name = "Criar ponto de restauração", What = "Permite voltar atrás se uma atualização ou driver causar problema. O Windows aceita um a cada 24 horas.", Button = "Criar ponto", Admin = true, Run = (s, l, c) => { Cmd(S(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -Command \"$ErrorActionPreference='Stop'; $w=$null; Checkpoint-Computer -Description 'NetGrid' -RestorePointType MODIFY_SETTINGS -WarningVariable w -WarningAction SilentlyContinue; if($w){ $w; exit 1 }\"", l, c); l("Ponto de restauração criado."); } },
                new Tool { Group = "Windows", Name = "Reparar arquivos do Windows", What = "Confere e corrige arquivos do sistema com DISM e SFC. Pode levar de 10 a 40 minutos.", Button = "Iniciar reparo", Admin = true, Run = (s, l, c) => { Cmd(S("dism.exe"), "/Online /Cleanup-Image /RestoreHealth", l, c); Cmd(S("sfc.exe"), "/scannow", l, c, Encoding.Unicode); } },
            };
        }
    }
}
