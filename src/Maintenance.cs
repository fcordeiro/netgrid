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
    public class Item { public string Key, Name, Detail; public bool Checked, Locked; public object Tag; public long Bytes; public Sev Sev; public List<Item> Items; public bool Manual, Personal; } // Locked = só informa; Items = o que há dentro da categoria; Manual = só entra se for marcado um a um; Personal = arquivo do usuário

    public class Tool
    {
        public string Group, Name, What, Button, Confirm, Link, Word; public bool Admin, Auto; public bool Refresh; public string Find, Stop; public static readonly string[] Pages = { "Desempenho", "Segurança", "Manutenção", "Ferramentas" };
        public string Page { get { return Group == "Desempenho" || Group == "Estabilidade" ? "Desempenho" : Group == "Vírus e ameaças" || Group == "Proteção do Windows" ? "Segurança" : Group == "Rede" || Group == "Análise de tráfego" || Group == "Pendrives e arquivos" ? "Ferramentas" : "Manutenção"; } } // Auto = a lista é imediata; Link = botão para outra ferramenta; Word = palavra a digitar para confirmar; Find = texto do botão de busca; Refresh = relê a lista depois de agir; Stop = a busca só termina quando o usuário manda, com este botão
        public Func<Action<string>, CancellationToken, List<Item>> List; // null = sem seleção
        public Action<List<Item>, Action<string>, CancellationToken> Run;
        public Func<string> Status; public Func<string, bool> Already; public string AlreadyText;
        public Func<Func<string, Action, System.Windows.Controls.Button>, System.Windows.FrameworkElement> View; public Func<List<Item>, DonutData> Chart; public Func<List<Item>, string> Ask, AskWord; public string Back; public bool Hidden; // Ask e AskWord = confirmação conforme o que foi marcado; Hidden = fora do menu, aberta por outra ferramenta (Back)
    }

    public static class Maintenance
    {
        // ---------- avisos para a tela ----------
        public static Action<double> OnProgress; public static Action<DonutData> OnShow; public static Action<int, int, string> OnFound; public static Action OnRefresh, OnReset; public static Action<Action<Action<string>>> OnDo; // OnDo = um painel pede para executar algo com andamento e registro
        public static void Progress(double pct) { var f = OnProgress; if (f != null) f(pct); }
        public static void Show(List<Slice> s, string big, string small) { var f = OnShow; if (f != null) f(new DonutData(s, big, small)); }
        public static void Found(int warn, int crit, string text) { var f = OnFound; if (f != null) f(warn, crit, text); }

        public static Action<Summary> OnDone; internal static void Done(Summary s) { var f = OnDone; if (f != null) f(s); }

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
            var m = new SystemInfo.MemStatus(); SystemInfo.GlobalMemoryStatusEx(m); Done(new Summary { Title = "Memória liberada", Label = "devolvidos à memória", Gain = Math.Max(0, b - a) * 1048576, Total = m.TotalPhys, FreeBefore = a * 1048576, FreeAfter = b * 1048576, Lines = { Tuple.Create("Programas que devolveram memória", n.ToString()) }, Note = b > a ? "O alívio é temporário: os programas voltam a ocupar memória conforme o uso." : "Os programas estão usando toda a memória que ocupam." });
        }

        // ---------- limpeza ----------
        [StructLayout(LayoutKind.Sequential)] struct RbInfo { public int Size; public long Bytes, Items; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref RbInfo i);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr h, string root, int flags);

        internal class Target { public List<string> Dirs = new List<string>(); public string Pattern = "*"; public int MinHours; public bool Recycle, Wu; public bool? Work; }
        static bool Link(string d) { try { return (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

        /// <summary>Percorre arquivos sem nunca atravessar junções ou links, para não sair da pasta-alvo.</summary>
        internal static IEnumerable<FileInfo> Files(string dir, string pat, bool rec, CancellationToken ct)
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
        internal static bool Old(FileInfo f, int h) { if (h == 0) return true; try { var lim = DateTime.UtcNow.AddHours(-h); return f.LastWriteTimeUtc < lim && f.CreationTimeUtc < lim; } catch { return false; } }

        static List<string> Profiles()
        {
            string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); if (!Util.IsAdmin) return new List<string> { me };
            try { return Directory.GetDirectories(Path.GetDirectoryName(me)).Where(d => !Link(d) && Directory.Exists(Path.Combine(d, @"AppData\Local"))).ToList(); } catch { return new List<string> { me }; }
        }

        internal static List<Item> CleanupList(Action<string> log, CancellationToken ct)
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
            add("Cache do Chrome, Edge, Brave, Vivaldi e Opera", "Não apaga senhas, histórico nem favoritos", new Target { Dirs = prof(@"Google\Chrome\User Data", caches).Concat(prof(@"Microsoft\Edge\User Data", caches)).Concat(prof(@"BraveSoftware\Brave-Browser\User Data", caches)).Concat(prof(@"Vivaldi\User Data", caches)).Concat(prof(@"Opera Software", caches)).ToList() }, false);
            add("Cache do Firefox", "Não apaga senhas, histórico nem favoritos", new Target { Dirs = prof(@"Mozilla\Firefox\Profiles", new[] { "cache2" }) }, false);
            add("Cache de sombreadores (DirectX)", "Jogos recriam na próxima abertura", new Target { Dirs = each("D3DSCache") }, false);
            add("Miniaturas de imagens", "O Windows recria ao abrir as pastas", new Target { Dirs = each(@"Microsoft\Windows\Explorer"), Pattern = "thumbcache_*.db" }, false);
            add("Lixeira", "Confirme com o cliente: não dá para recuperar depois", new Target { Recycle = true }, false);
            foreach (var i in l2.ToList())
            {
                var t = (Target)i.Tag; long b = 0; log("Medindo: " + i.Name);
                if (t.Recycle) { var q = new RbInfo { Size = Marshal.SizeOf(typeof(RbInfo)) }; if (SHQueryRecycleBin(null, ref q) == 0) b = q.Bytes; }
                else foreach (var f in TargetFiles(t, ct)) if (Old(f, t.MinHours)) try { b += f.Length; } catch { }
                if (b == 0) l2.Remove(i); else { i.Bytes = b; i.Detail = Util.Bytes(b) + " · " + i.Detail; }
            }
            return l2;
        }

        /// <summary>Limpa um alvo e devolve os bytes apagados. O que está em uso é mantido.</summary>
        internal static long CleanTarget(Target t, Action<string> log, CancellationToken ct, Action<long> step)
        {
            long b = 0; int busy = 0;
            if (t.Recycle) { var q = new RbInfo { Size = Marshal.SizeOf(typeof(RbInfo)) }; SHQueryRecycleBin(null, ref q); if (SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0) { b = q.Bytes; step(b); } return b; }
            if (t.Wu) Util.Run(Util.Sys("net.exe"), "stop wuauserv /y", 40000);
            try { foreach (var f in TargetFiles(t, ct).ToList()) { ct.ThrowIfCancellationRequested(); if (!Old(f, t.MinHours)) continue; try { long n = f.Length; if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); b += n; step(n); } catch { busy++; } } }
            finally { if (t.Wu) Util.Run(Util.Sys("net.exe"), "start wuauserv", 40000); }
            if (busy > 0) log("  " + busy + " arquivos em uso foram mantidos"); return b;
        }

        static void Cleanup(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            Cleaner.Run(new List<Item> { new Item { Name = "Limpeza", Items = sel.Select(i => { var t = (Target)i.Tag; return new Item { Name = i.Name, Bytes = i.Bytes, Checked = true, Tag = (Cleaner.Act)((l, c, s) => CleanTarget(t, l, c, s)) }; }).ToList() } }, log, ct);
        }

        // ---------- comandos ----------
        static readonly Regex Ansi = new Regex(@"\x1B\[[0-9;?]*[A-Za-z]");
        static readonly Regex Percent = new Regex(@"(\d{1,3})(?:[.,]\d+)?\s?%");
        public static double Pct(string s) { var m = Percent.Matches(s); double v = m.Count == 0 ? -1 : double.Parse(m[m.Count - 1].Groups[1].Value); return v > 100 ? -1 : v; }
        static void Cmd(string exe, string args, Action<string> log, CancellationToken ct, Encoding enc = null)
        {
            string last = null; var pct = new Stopwatch(); log("> " + Path.GetFileName(exe) + " " + args);
            var r = Util.Run(exe, args, 0, enc, s => { s = Ansi.Replace(s.Replace("\0", ""), ""); int k = s.LastIndexOf('\r'); if (k >= 0) s = s.Substring(k + 1); s = s.Trim(); if (s.Length <= 2 || s == last) return; double pc = Pct(s); if (pc >= 0) Progress(pc); if (pc >= 0 && s.StartsWith("Progress")) return; if (Percent.IsMatch(s) && !s.Contains("100")) { if (pct.IsRunning && pct.ElapsedMilliseconds < 5000) return; pct.Restart(); } last = s; log(s); }, ct);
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
            int ok = 0, n = 0; foreach (var i in sel) { Progress(100.0 * n++ / sel.Count); log("Atualizando " + i.Name); try { bool cut = i.Key.EndsWith("…"); WingetOne("upgrade --id \"" + i.Key.TrimEnd('…') + "\"" + (cut ? "" : " --exact") + " --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", log, ct); ok++; } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Não atualizou " + i.Name + ": " + e.Message); } }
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
            dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session")); int ok = 0, n0 = 0; bool reboot = false;
            foreach (var i in sel)
            {
                ct.ThrowIfCancellationRequested(); Progress(100.0 * n0++ / sel.Count); dynamic c = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")); dynamic u = i.Tag; if (!u.EulaAccepted) u.AcceptEula(); c.Add(u);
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

        public const string CleanName = "Limpar o disco";
        public static List<Tool> Tools()
        {
            return new List<Tool> {
                new Tool { Group = "Desempenho", Name = "O que está pesando agora", What = "Observa o computador por 30 segundos e aponta o culpado pela lentidão: programa, driver, memória, disco ou calor. Comece quando ele estiver lento.", Button = "Observar", Find = "Observar por 30 segundos", Admin = true, View = b => new BarsView(() => Perf.Live, "Os programas que mais usam o processador aparecem aqui."), List = Perf.Watch },
                new Tool { Group = "Desempenho", Name = "Programas que atrasam o início", What = "Mostra quanto cada programa pesa quando você entra no Windows, na medição feita pelo próprio sistema. Dá para desligar e religar cada um; nada é desinstalado.", Button = "Ligar ou desligar selecionados", Find = "Analisar", Admin = true, Auto = true, Refresh = true, View = b => new BarsView(() => Boot.Bars, "Sem medição do Windows para mostrar."), List = Boot.List, Run = Boot.Run },
                new Tool { Group = "Desempenho", Name = "Peças abaixo do potencial", What = "Descobre se memória, tela, SSD ou processador estão configurados para render menos do que podem.", Button = "Abrir ajuste", Find = "Analisar", Auto = true, View = b => new BarsView(() => Parts.Bars, "Analisando as peças…") { Max = 100 }, List = Parts.Check, Run = Parts.Open },
                new Tool { Group = "Desempenho", Name = "Travadinhas e estalos de áudio", What = "Mede quanto tempo cada driver segura o processador e mostra qual causa cortes no som e engasgos em jogos. Use o computador durante a medição.", Button = "Medir", Find = "Medir por 30 segundos", Admin = true, View = b => new BarsView(() => Latency.Live, "Os drivers mais demorados aparecem aqui."), List = Latency.Measure },
                new Tool { Group = "Desempenho", Name = "Velocidade real do disco", What = "Grava e lê um arquivo temporário para medir a velocidade de verdade e compara com o esperado para o tipo de disco. Leva até 25 segundos por disco, ou cerca de 1 minuto se precisar confirmar um resultado baixo, e apaga o arquivo no fim.", Button = "Testar selecionados", Admin = true, Auto = true, View = b => new BarsView(() => DiskTest.Bars, "O resultado aparece aqui. O meio da barra é o esperado.") { Max = 100 }, List = DiskTest.Volumes, Run = DiskTest.Run },
                new Tool { Group = "Estabilidade", Name = "Telas azuis e desligamentos", What = "Lê os registros de falhas dos últimos 90 dias e explica em português o que aconteceu: driver, memória, disco, vídeo ou energia.", Button = "Analisar", Find = "Analisar", Admin = true, View = b => new EventsView(() => Crash.Marks, 90, true), List = Crash.List },
                new Tool { Group = "Estabilidade", Name = "Saúde dos discos", What = "Lê o desgaste, a temperatura e os erros que cada SSD ou HD registra sobre si mesmo e avisa quando é hora de copiar os arquivos.", Button = "Analisar", Find = "Analisar", Admin = true, Auto = true, View = b => new BarsView(() => DiskHealth.Bars, "Lendo os discos…") { Max = 100 }, List = DiskHealth.List },
                new Tool { Group = "Estabilidade", Name = "Bateria e suspensão", What = "Mostra quanto a bateria perdeu desde nova e o que faz o computador ligar sozinho. Aparelhos podem ser impedidos de acordá-lo, e a mudança pode ser desfeita.", Button = "Aplicar selecionados", Find = "Analisar", Admin = true, Auto = true, Refresh = true, View = b => new BarsView(() => Power.Bars, "Sem bateria para mostrar.") { Max = 100 }, List = Power.List, Run = Power.Run },
                new Tool { Group = "Estabilidade", Name = "Histórico de problemas", What = "Cruza as falhas dos últimos 60 dias com atualizações, drivers e programas instalados, para mostrar o que mudou logo antes de o problema começar.", Button = "Analisar", Find = "Analisar", Admin = true, View = b => new EventsView(() => History.Marks, 60), List = History.List },
                new Tool { Group = "Limpeza", Name = "Liberar memória", What = "Pede aos programas que devolvam a memória ociosa e limpa o cache em espera. O alívio é temporário: se a memória enche sempre, o caminho é fechar programas ou ampliar a RAM.", Button = "Liberar memória", Admin = true, View = b => new LiveDonut(ViewData.Memory, 2), Run = (s, l, c) => FreeMemory(l) },
                new Tool { Group = "Limpeza", Name = "Limpeza de disco", What = "Apaga arquivos descartáveis. Documentos, fotos e a pasta Downloads não são tocados.", Button = "Limpar selecionados", Confirm = "Os arquivos selecionados serão apagados definitivamente, sem passar pela Lixeira.", View = b => new LiveDonut(ViewData.Drives), Chart = ViewData.Bytes, List = CleanupList, Run = Cleanup },
                new Tool { Group = "Limpeza", Name = "Limpeza profunda do Windows", What = "Remove versões antigas de componentes guardadas depois das atualizações. Pode levar de 5 a 30 minutos.", Button = "Iniciar limpeza profunda", Confirm = "Versões substituídas dos componentes serão removidas. Não desligue o computador durante o processo.", Admin = true, View = b => new Ring("Pronto"), Run = (s, l, c) => Cmd(S("dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup", l, c) },
                new Tool { Group = "Discos", Name = "O que ocupa o disco", What = "Soma os arquivos por tipo de uso e lista os maiores. A análise só lê. Depois dela, o botão Limpar mostra o que pode ser apagado, e você escolhe.", Button = "Analisar", Auto = true, View = b => new LiveDonut(ViewData.Drives), List = (l, c) => { var v = Volumes(); foreach (var i in v) { i.Checked = i.Key == Environment.SystemDirectory.Substring(0, 1); i.Detail = ((DiskInfo)i.Tag).FreeGb.ToString("0") + " GB livres de " + ((DiskInfo)i.Tag).TotalGb.ToString("0") + " GB"; } return v; }, Run = DiskUse.Run },
                new Tool { Group = "Discos", Name = CleanName, Hidden = true, Back = "O que ocupa o disco", What = "Marque o que pode sair. Abra uma categoria para ver e escolher item por item. Nada é apagado antes da confirmação.", Button = "Limpar selecionados", Find = "Procurar o que limpar", View = b => new LiveDonut(ViewData.Drives), Chart = Cleaner.Chart, Ask = Cleaner.Ask, AskWord = Cleaner.Word, List = Cleaner.List, Run = Cleaner.Run },
                new Tool { Group = "Discos", Name = "Otimizar ou desfragmentar", What = "Usa o otimizador do Windows, que escolhe o método certo: desfragmenta HD e envia TRIM ao SSD. SSD nunca é desfragmentado à força.", Button = "Otimizar selecionados", Confirm = "Em um HD grande isso pode levar horas. O computador pode ser usado, mas ficará mais lento.", Admin = true, Auto = true, View = b => new DiskMapPanel(b), List = (l, c) => Volumes(), Run = (s, l, c) => { foreach (var i in s) Cmd(S("defrag.exe"), i.Key + ": /O /U", l, c); } },
                new Tool { Group = "Discos", Name = "Ativar TRIM", What = "O TRIM avisa o SSD quais blocos estão livres e mantém a velocidade de gravação.", Button = "Ativar TRIM", Admin = true, Status = TrimStatus, View = b => new TrimView(), Already = x => x.Contains("já está ativado"), AlreadyText = "TRIM já está ativado", Run = (s, l, c) => { Cmd(S("fsutil.exe"), "behavior set DisableDeleteNotify 0", l, c); l(TrimStatus()); } },
                new Tool { Group = "Discos", Name = "Verificar erros no disco", What = "Examina o disco do Windows com o sistema em uso. Problemas simples são corrigidos na hora.", Button = "Verificar disco", Admin = true, View = b => new Ring("Pronto"), Run = (s, l, c) => Cmd(S("chkdsk.exe"), Environment.SystemDirectory.Substring(0, 2) + " /scan", l, c, Encoding.Default) },
                new Tool { Group = "Proteção do Windows", Name = "Nota de segurança", What = "Confere as principais proteções do Windows e liga as que faltam. O que o NetGrid muda aqui pode ser desfeito.", Button = "Aplicar selecionados", Find = "Conferir", Confirm = "As proteções marcadas serão ligadas, ou desfeitas nos itens “Desfazer”. Leia a observação de cada uma antes. Algumas valem só depois de reiniciar.", Admin = true, Auto = true, Refresh = true, View = b => new ShieldView(() => Guard.Score, "proteções em ordem"), List = Guard.List, Run = Guard.Run },
                new Tool { Group = "Proteção do Windows", Name = "Certificados do Secure Boot", What = "Os certificados de 2011 que protegem a inicialização venceram em 2026. Confere, na memória da placa-mãe, se este computador já recebeu os novos. Só lê.", Button = "Conferir", Find = "Conferir", Admin = true, Auto = true, View = b => new ShieldView(() => Guard.Certs, "certificados novos instalados"), List = Guard.CertList },
                new Tool { Group = "Proteção do Windows", Name = "Quem usa a internet", What = "Lista cada programa conectado, com quem ele fala e quem o assina. Um clique bloqueia a saída dele no firewall, e outro libera. Só conexões TCP; as ferramentas do Windows não podem ser bloqueadas aqui.", Button = "Bloquear ou liberar selecionados", Find = "Observar por 10 segundos", Confirm = "Os programas marcados perdem o acesso à internet, e os já bloqueados voltam a ter.", Admin = true, Refresh = true, View = b => new BarsView(Guard.Talk, "Nenhum programa conectado à internet agora.", 3), List = Guard.ConnList, Run = Guard.ConnRun },
                new Tool { Group = "Proteção do Windows", Name = "Drivers vulneráveis", What = "Compara os drivers deste computador com a lista de bloqueio da Microsoft, que vem no Windows. São drivers legítimos com falhas que invasores aproveitam.", Button = "Aplicar selecionados", Find = "Comparar", Admin = true, Refresh = true, View = b => new ShieldView(() => BadDrivers.Found, "drivers fora da lista de bloqueio", "Não conferido"), List = BadDrivers.List, Run = BadDrivers.Run },
                new Tool { Group = "Proteção do Windows", Name = "Tudo o que inicia sozinho", What = "Reúne programas, serviços, tarefas, drivers e extensões que o Windows carrega sem ninguém pedir, destaca os sem assinatura e permite desligar, com volta. Leva cerca de 1 minuto.", Button = "Desligar selecionados", Find = "Procurar", Confirm = "Os itens marcados deixam de iniciar sozinhos, ou voltam nos itens “Desfazer”. Desligue só o que você reconhece: um programa pode depender de um serviço.", Admin = true, Refresh = true, View = b => new BarsView(() => AutoStart.Bars, "A contagem por tipo aparece aqui."), List = AutoStart.List, Run = AutoStart.Run },
                new Tool { Group = "Vírus e ameaças", Name = "Inspeção de ameaças", What = "Procura rastros de trojans, rootkits e sequestro de dados: processos ocultos, programas disfarçados, inicialização alterada, drivers sem assinatura e avisos de resgate. São indícios, não prova. Leva cerca de 1 minuto.", Button = "Tratar selecionados", Confirm = "O que inicia sozinho será desligado, com backup, e os arquivos serão examinados pelo Microsoft Defender. O NetGrid não apaga nenhum arquivo por conta própria.", Admin = true, Status = Threats.Protection, View = b => new Radar("Pronto para inspecionar"), List = Threats.Inspect, Run = Threats.Treat },
                new Tool { Group = "Vírus e ameaças", Name = "Adware e navegadores", What = "Procura o que os antivírus costumam deixar passar: página inicial e buscador trocados, extensões instaladas à força, atalhos alterados, sites que mandam propaganda e programas indesejados.", Button = "Corrigir selecionados", Confirm = "As regras impostas e os atalhos serão corrigidos, com backup. Programas indesejados abrem o próprio desinstalador.", Admin = true, View = b => new Radar("Pronto para procurar"), List = Shield.AdwareList, Run = Shield.AdwareRun },
                new Tool { Group = "Vírus e ameaças", Name = "Reputação na nuvem", What = "Consulta programas sem assinatura numa base que reúne mais de 30 antivírus. Só a impressão digital do arquivo é enviada, nunca o arquivo. Serviço da Team Cymru, gratuito para uso não comercial.", Button = "Isolar selecionados", Confirm = "O que inicia sozinho será desligado e os arquivos irão para a quarentena do NetGrid, de onde podem voltar.", Admin = true, View = b => new Radar("Pronto para consultar"), List = Shield.Reputation, Run = Shield.ReputationRun },
                new Tool { Group = "Vírus e ameaças", Name = "Exame antivírus", What = "Usa o Microsoft Defender, que já vem no Windows e reconhece vírus, trojans, spyware e sequestradores de dados. O que ele confirmar vai para a quarentena, de onde pode ser recuperado.", Button = "Iniciar exame", Admin = true, Auto = true, Status = Threats.Protection, View = b => new Radar("Pronto para examinar"), List = Threats.ScanOptions, Run = Threats.Scan },
                new Tool { Group = "Vírus e ameaças", Name = "Exame contra rootkits", What = "Reinicia o computador e examina o disco antes de o Windows carregar, quando um rootkit não consegue se esconder. É o Microsoft Defender Offline e leva cerca de 15 minutos.", Button = "Reiniciar e examinar", Confirm = "O computador reinicia em instantes. Salve os trabalhos abertos. Se o disco usa BitLocker, tenha a chave de recuperação à mão.", Admin = true, View = b => new Radar("Exame fora do Windows"), Run = (s, l, c) => Threats.Offline(l) },
                new Tool { Group = "Vírus e ameaças", Name = "Segunda opinião", What = "Baixa ferramentas de outros fabricantes direto do site oficial, confere a assinatura digital e abre. Elas usam motores próprios e acham o que o Defender não vê. O exame é feito na janela de cada uma.", Button = "Baixar e abrir", Admin = true, Auto = true, View = b => new Radar("Outro motor, outro olhar"), List = Shield.VendorList, Run = Shield.VendorRun },
                new Tool { Group = "Vírus e ameaças", Name = "Blindar o Defender", What = "Liga proteções fortes que o Windows traz desligadas. A configuração atual é guardada e pode voltar.", Button = "Ligar selecionados", Confirm = "As proteções marcadas passam a valer na hora. Se algum programa de confiança for bloqueado, volte aqui e desfaça.", Admin = true, Auto = true, View = b => new ShieldView(() => Shield.Score, "proteções extras ligadas"), List = Shield.HardenList, Run = Shield.HardenRun },
                new Tool { Group = "Vírus e ameaças", Name = "Quarentena", What = "Arquivos que o NetGrid isolou. Ficam sem poder ser executados até você decidir. Devolva só o que tiver certeza de que é seguro.", Button = "Devolver selecionados", Confirm = "Os arquivos voltam para o lugar de origem e poderão ser executados.", Admin = true, Auto = true, View = b => new Ring("Isolados"), List = Quarantine.List, Run = Quarantine.Restore },
                new Tool { Group = "Pendrives e arquivos", Name = "Vacinar pendrive", What = "Impede o início automático: nenhum vírus consegue se instalar no arquivo que o Windows abre sozinho. Vale para o pendrive e para o computador. Não substitui o antivírus: um arquivo infectado ainda pode ser aberto por alguém.", Button = "Aplicar", Admin = true, Auto = true, View = b => new ShieldView(() => Usb.Score, "computador e pendrives vacinados"), List = Usb.VaccineList, Run = Usb.VaccineRun },
                new Tool { Group = "Pendrives e arquivos", Name = "Limpar pendrive infectado", What = "Para o vírus que esconde as pastas e deixa atalhos no lugar. Isola os arquivos falsos, mostra os verdadeiros de novo e examina tudo.", Button = "Limpar selecionados", Confirm = "Os arquivos suspeitos vão para a quarentena do NetGrid, de onde podem voltar. Seus arquivos não são apagados.", Admin = true, View = b => new Radar("Conecte o pendrive"), List = Usb.CleanList, Run = Usb.CleanRun },
                new Tool { Group = "Pendrives e arquivos", Name = "Recuperar arquivos", What = "Acha arquivos apagados ou perdidos em pendrives, cartões e discos. Só lê o disco de origem e salva em outro. Quanto antes, melhor.", Button = "Recuperar selecionados", Admin = true, View = b => new RecoverPanel(b), List = Recover.List, Run = Recover.Run },
                new Tool { Group = "Pendrives e arquivos", Name = "Apagar arquivos sem volta", What = "Sobrescreve os arquivos escolhidos com dados aleatórios, embaralha o nome e apaga, sem passar pela Lixeira. Em HD, a recuperação fica praticamente impossível. Em SSD e pendrive as chances caem muito, mas nenhum programa garante 100%.", Button = "Apagar sem volta", Confirm = "Os arquivos marcados serão destruídos. Não há como desfazer.", Word = "APAGAR", Admin = true, Auto = true, View = b => new ShredPanel(b), List = Usb.ShredList, Run = Usb.ShredRun },
                new Tool { Group = "Pendrives e arquivos", Name = "Apagar pendrive sem volta", What = "Grava dados aleatórios em todo o pendrive, confere e formata. Ninguém recupera depois com programas comuns. Memória flash guarda uma reserva que nenhum programa alcança: para dados muito sensíveis, destrua o pendrive.", Button = "Apagar tudo", Confirm = "TODO o conteúdo do pendrive marcado será destruído. Não há como desfazer.", Word = "APAGAR", Admin = true, Auto = true, View = b => new Ring("Pronto"), List = Usb.WipeList, Run = Usb.WipeRun },
                new Tool { Group = "Pendrives e arquivos", Name = "Apagar rastros no espaço livre", What = "Opção mais leve: sobrescreve só o espaço livre, para que arquivos já apagados não possam ser recuperados. Os arquivos atuais ficam intactos. Vale para HD mecânico e pendrive; em SSD fica bloqueado.", Button = "Sobrescrever espaço livre", Confirm = "Arquivos já apagados deixarão de ser recuperáveis. Recupere antes o que fizer falta. Pode levar horas em discos grandes.", Admin = true, Auto = true, View = b => new Ring("Pronto"), List = Usb.FreeList, Run = Usb.FreeRun },
                new Tool { Group = "Atualizações", Name = "Atualizar programas", What = "Procura versões novas dos programas instalados, usando o winget da Microsoft.", Button = "Atualizar selecionados", Confirm = "Os programas selecionados serão atualizados e as licenças deles aceitas em nome do cliente. Salve os trabalhos abertos: alguns programas podem fechar.", View = b => new Ring("Pronto"), List = WingetList, Run = WingetRun },
                new Tool { Group = "Atualizações", Name = "Atualizar drivers", What = "Procura drivers homologados no Windows Update. Sites de terceiros não são usados.", Button = "Instalar selecionados", Confirm = "A tela pode piscar e a rede pode cair por instantes. Crie um ponto de restauração antes.", Admin = true, View = b => new Ring("Pronto"), List = DriverList, Run = DriverRun },
                new Tool { Group = "Rede", Name = "Aparelhos na rede", What = "Mostra tudo o que está ligado ao mesmo roteador e destaca o que você ainda não reconheceu. Use só em redes suas ou com autorização do dono.", Button = "Marcar ou esquecer selecionados", Find = "Procurar aparelhos", Refresh = true, View = b => new LanView(() => Lan.Devices), List = Lan.List, Run = Lan.Mark },
                new Tool { Group = "Rede", Name = "Gravador de falhas", What = "Para a internet que cai e volta. Fica de vigia por horas e, no fim, mostra a que horas falhou, por quanto tempo e em que trecho: computador, roteador ou provedor.", Button = "Gravar", Find = "Começar a gravar", Stop = "Parar e ver o resultado", View = b => new RecorderPanel(b), List = Recorder.Watch },
                new Tool { Group = "Rede", Name = "Definir DNS", What = "O DNS transforma nomes de sites em endereços. Compara o atual, o padrão do programa e os principais públicos nesta conexão, recomenda o mais rápido e troca o do Windows, se você quiser.", Button = "Testar DNS", Admin = true, View = b => new DnsPanel(b), Run = (s, l, c) => DnsSet.Compare(l, c) },
                new Tool { Group = "Rede", Name = "Limpar cache de DNS", What = "Resolve sites que não abrem depois de mudarem de endereço.", Button = "Limpar cache", View = b => new NetView { Mid = "Servidor DNS", Query = ViewData.DnsCount }, Run = (s, l, c) => Cmd(S("ipconfig.exe"), "/flushdns", l, c) },
                new Tool { Group = "Rede", Name = "Renovar endereço IP", What = "Pede um novo endereço ao roteador.", Button = "Renovar IP", Confirm = "A conexão cai por alguns segundos.", Admin = true, View = b => new NetView { Query = ViewData.IpInfo }, Run = (s, l, c) => { Util.Run(S("ipconfig.exe"), "/release", 30000); Cmd(S("ipconfig.exe"), "/renew", l, c); } },
                new Tool { Group = "Rede", Name = "Restaurar ajuste automático do TCP", What = "Devolve ao padrão a janela de recepção do Windows, que alguns “otimizadores” desativam.", Button = "Restaurar", Admin = true, View = b => new NetView { Query = ViewData.TcpInfo }, Run = (s, l, c) => Cmd(S("netsh.exe"), "interface tcp set global autotuninglevel=normal", l, c) },
                new Tool { Group = "Rede", Name = "Redefinir a rede", What = "Restaura Winsock e TCP/IP ao estado original. Use quando nada mais resolver.", Button = "Redefinir rede", Confirm = "IP fixo, se houver, será perdido, e algumas VPNs precisarão ser reinstaladas. Anote as configurações. É preciso reiniciar depois.", Admin = true, View = b => new NetView { Query = ViewData.IpInfo }, Run = (s, l, c) => { Cmd(S("netsh.exe"), "winsock reset", l, c); try { Cmd(S("netsh.exe"), "int ip reset", l, c); } catch (OperationCanceledException) { throw; } catch (Exception e) { l("O TCP/IP retornou um aviso, comum neste comando: " + e.Message); } l("Reinicie o computador para concluir."); } },
                new Tool { Group = "Análise de tráfego", Name = "Raio X de um programa", What = "Mostra com quais servidores um jogo ou aplicativo fala, de quem eles são e se a demora está no caminho, no servidor ou na sua internet.", Button = "Gravar", Find = "Começar a gravar", Stop = "Parar e ver o resultado", Admin = true, View = b => new XRayPanel(b), List = XRay.Run },
                new Tool { Group = "Análise de tráfego", Name = "Qualidade de chamada", What = "Mede a perda e a variação da voz e do vídeo em Teams, Zoom, Discord e parecidos, e diz se a falha está na sua rede, no provedor ou do outro lado.", Button = "Gravar", Find = "Começar a medir", Stop = "Parar e ver o resultado", Admin = true, View = b => new CallPanel(b), List = Calls.Run },
                new Tool { Group = "Análise de tráfego", Name = "Tráfego sem proteção", What = "Avisa quando um programa, site ou aparelho usa HTTP, FTP, Telnet ou e-mail sem criptografia, e se alguma senha passou aberta.", Button = "Observar", Find = "Começar a observar", Stop = "Parar e ver o resultado", Admin = true, View = b => new PlainPanel(b), List = Plain.Run },
                new Tool { Group = "Análise de tráfego", Name = "Abrir captura de outro PC", What = "Analisa um arquivo .pcap recebido e gera o mesmo relatório do diagnóstico, sem precisar entender de Wireshark.", Button = "Analisar", Find = "Analisar", View = b => new ForeignPanel(b), List = Foreign.Run },
                new Tool { Group = "Windows", Name = "Criar ponto de restauração", What = "Permite voltar atrás se uma atualização ou driver causar problema. O Windows aceita um a cada 24 horas.", Button = "Criar ponto", Admin = true, View = b => new TimelineView(ViewData.RestorePoints, "Nenhum ponto de restauração guardado."), Run = (s, l, c) => { Cmd(S(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -Command \"$ErrorActionPreference='Stop'; $w=$null; Checkpoint-Computer -Description 'NetGrid' -RestorePointType MODIFY_SETTINGS -WarningVariable w -WarningAction SilentlyContinue; if($w){ $w; exit 1 }\"", l, c); l("Ponto de restauração criado."); } },
                new Tool { Group = "Windows", Name = "Reparar arquivos do Windows", What = "Confere e corrige arquivos do sistema com DISM e SFC. Pode levar de 10 a 40 minutos.", Button = "Iniciar reparo", Admin = true, View = b => new Ring("Pronto"), Run = (s, l, c) => { Cmd(S("dism.exe"), "/Online /Cleanup-Image /RestoreHealth", l, c); Cmd(S("sfc.exe"), "/scannow", l, c, Encoding.Unicode); } },
                new Tool { Group = "Windows", Name = "Reparar o registro", What = "Corrige entradas que apontam para programas que não existem mais e associações quebradas. Na dúvida, a entrada fica como está. Um backup é gravado e conferido antes de qualquer mudança. Isso elimina erros; não deixa o computador mais rápido.", Button = "Corrigir selecionados", Confirm = "As entradas selecionadas serão corrigidas depois de um backup automático. Para desfazer, use Restaurar backup do registro.", Link = "Restaurar backup do registro", Admin = true, View = b => new LiveDonut(null), Chart = ViewData.Groups, List = (l, c) => RegFix.Find(l, c), Run = RegFix.Run },
                new Tool { Group = "Windows", Name = "Restaurar backup do registro", What = "Desfaz os reparos do NetGrid, devolvendo as entradas ao que eram. Os backups ficam neste computador, em ProgramData\\NetGrid\\Registro.", Button = "Restaurar selecionados", Confirm = "As entradas guardadas no backup voltarão ao registro, substituindo as atuais.", Admin = true, Auto = true, View = b => new TimelineView(ViewData.RegBackups, "Nenhum backup ainda. O primeiro é criado ao reparar o registro."), List = RegFix.Backups, Run = RegFix.Restore },
            };
        }
    }
}
