using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetGrid
{
    /// <summary>Resultado de uma limpeza, para o resumo na tela.</summary>
    public class Summary { public string Title, Label, Note; public double Gain, Total, FreeBefore, FreeAfter; public List<Tuple<string, string>> Lines = new List<Tuple<string, string>>(); }

    /// <summary>Limpeza por categorias. Cada item sabe se apagar sozinho e devolve quantos bytes apagou.</summary>
    public static partial class Cleaner
    {
        public delegate long Act(Action<string> log, CancellationToken ct, Action<long> step);

        /// <summary>Pastas de partida. Os testes trocam por uma árvore descartável.</summary>
        public class Roots
        {
            public string Profile, Local, Roaming, Sys, Desktop, Docs, Downloads, Videos, Shots; public bool Admin, Battery = true; public bool? ClaudeOpen; public int IdleDays = 7; public long Ram, Peak;
            public static Roots Real()
            {
                long ram, peak; Commit(out ram, out peak);
                return new Roots { Ram = ram, Peak = peak, Battery = HasBattery(), Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Sys = Path.GetPathRoot(Environment.SystemDirectory), Admin = Util.IsAdmin,
                    Desktop = Known("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), Docs = Known("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), Downloads = Known("374DE290-123F-4565-9164-39C4925E467B"), Videos = Known("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), Shots = Known("B7BEDE81-DF94-4682-A7D8-57A52620B86F") };
            }
            internal IEnumerable<string> All { get { return new[] { Profile, Local, Roaming, Desktop, Docs, Downloads, Videos, Shots }.Where(x => !string.IsNullOrEmpty(x)); } }
        }
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, int flags, IntPtr token, out IntPtr path);
        static string Known(string id) { IntPtr p; if (SHGetKnownFolderPath(new Guid(id), 0, IntPtr.Zero, out p) != 0) return null; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }

        // ---------- percorrer e apagar sem sair da pasta ----------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)] struct Find { public uint Attr; public long Created, Read, Written; public uint SizeHigh, SizeLow, Tag, R1; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alt; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFile(string p, out Find f);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);

        /// <summary>Junção ou link simbólico. Pastas do OneDrive também usam pontos de nova análise, mas não levam a outro lugar.</summary>
        static bool Leads(FileSystemInfo e)
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return false; Find f; var h = FindFirstFile(e.FullName, out f); if (h == new IntPtr(-1)) return true; FindClose(h); return (f.Tag & 0x20000000) != 0;
        }
        /// <summary>Só existe na nuvem: não ocupa espaço aqui, e apagar tiraria a única cópia.</summary>
        static bool CloudOnly(FileSystemInfo e) { return ((int)e.Attributes & 0x441000) != 0; }
        static bool Under(string p, string root) { return !string.IsNullOrEmpty(root) && (p.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

        internal static IEnumerable<FileInfo> Walk(string dir, CancellationToken ct)
        {
            var st = new Stack<DirectoryInfo>(); var d0 = new DirectoryInfo(dir); if (d0.Exists && !Leads(d0)) st.Push(d0);
            while (st.Count > 0)
            {
                ct.ThrowIfCancellationRequested(); FileSystemInfo[] all; try { all = st.Pop().GetFileSystemInfos(); } catch { continue; }
                foreach (var e in all) { var d = e as DirectoryInfo; if (d == null) yield return (FileInfo)e; else if (!Leads(d)) st.Push(d); }
            }
        }
        static long Size(string dir, CancellationToken ct) { long n = 0; foreach (var f in Walk(dir, ct)) try { n += f.Length; } catch { } return n; }

        /// <summary>Apaga os arquivos aceitos pelo filtro e as pastas que ficarem vazias. Um link é desfeito, nunca seguido.</summary>
        static long Remove(FileSystemInfo e, Func<FileInfo, bool> ok, CancellationToken ct, Action<long> step, ref int kept)
        {
            ct.ThrowIfCancellationRequested(); var d = e as DirectoryInfo; long n = 0;
            if (d == null)
            {
                var f = (FileInfo)e; if (ok != null && !ok(f)) return 0;
                try { n = f.Length; if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); step(n); return n; } catch { kept++; return 0; }
            }
            if (Leads(d)) { if (ok == null) try { d.Delete(); } catch { kept++; } return 0; }
            FileSystemInfo[] all; try { all = d.GetFileSystemInfos(); } catch { kept++; return 0; }
            foreach (var x in all) n += Remove(x, ok, ct, step, ref kept);
            try { if ((d.Attributes & FileAttributes.ReadOnly) != 0) d.Attributes &= ~FileAttributes.ReadOnly; d.Delete(); } catch { /* sobrou algo dentro */ } return n;
        }

        const string Doomed = ".netgrid-apagar";
        /// <summary>
        /// Apaga uma pasta por inteiro ou não mexe nela. Renomear falha se algum programa estiver com um arquivo dela aberto,
        /// então um cache em uso nunca fica pela metade.
        /// </summary>
        static long RemoveWhole(string dir, Action<string> log, CancellationToken ct, Action<long> step)
        {
            string t = dir.TrimEnd('\\') + Doomed; int kept = 0; long n = 0; ct.ThrowIfCancellationRequested();
            if (Directory.Exists(t)) n += Remove(new DirectoryInfo(t), null, ct, step, ref kept); // sobra de uma limpeza interrompida
            if (!Directory.Exists(dir)) return n;
            try { Directory.Move(dir, t); } catch { log("  Em uso, mantido: " + dir); return n; }
            // Depois de renomeada a pasta já não serve a ninguém: termina mesmo que o usuário interrompa.
            return n + Remove(new DirectoryInfo(t), null, CancellationToken.None, step, ref kept);
        }

        // ---------- montagem ----------
        static Item Cat(string name, string detail, IEnumerable<Item> items)
        {
            var l = items.Where(i => i != null).OrderByDescending(i => i.Bytes).ToList(); return new Item { Key = name, Name = name, Detail = detail, Items = l, Bytes = l.Sum(i => i.Bytes), Checked = l.Any(i => i.Checked) };
        }
        static Item One(string name, string detail, long bytes, bool on, Act act) { return new Item { Name = name, Detail = detail, Bytes = bytes, Checked = on, Manual = !on, Tag = act }; }

        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            var r = Roots.Real(); var cats = new List<Item>(); Item trash = null, tools = null, sys = null, talks = null; var caches = new List<Item>(); var own = new List<Item>();
            Parallel.Invoke(new ParallelOptions { CancellationToken = ct },
                () => { log("Procurando instalações anteriores do Windows"); sys = OldWindows(r, ct); },
                () => { log("Medindo caches, temporários e Lixeira"); foreach (var i in Maintenance.CleanupList(x => { }, ct)) { var t = (Maintenance.Target)i.Tag; bool work = t.Work == true; string note = i.Detail.Substring(i.Detail.IndexOf(" · ") + 3); var it = One(i.Name, note, i.Bytes, !work, (l, c, s) => Maintenance.CleanTarget(t, l, c, s)); if (t.Recycle) trash = it; else caches.Add(it); } },
                () => { log("Medindo as pastas pessoais"); own = Personal(r, ct); },
                () => { log("Procurando caches e repositórios das ferramentas de desenvolvimento"); tools = DevTools(r, log, ct); },
                () => { log("Conferindo se o trabalho das conversas antigas do Claude Code está em commits"); talks = Talks(r, log, ct); });
            cats.Add(sys); cats.Add(Cat("Caches e arquivos temporários", "Sobras de programas, do Windows e dos navegadores. Senhas, histórico e favoritos ficam", caches)); cats.Add(Memory(r));
            if (trash != null) { trash.Detail = "Depois de esvaziada, não dá para recuperar"; cats.Add(Cat("Lixeira", trash.Detail, new[] { trash })); }
            cats.AddRange(own); cats.Add(tools); cats.Add(talks); if (!r.Admin) log("Sem administrador, ficam de fora a hibernação, as instalações anteriores e parte dos temporários do Windows.");
            return Shown(cats);
        }
        /// <summary>Só aparece a categoria que tem algo a limpar.</summary>
        public static List<Item> Shown(IEnumerable<Item> cats) { return cats.Where(c => c != null && c.Items.Any(i => !i.Locked)).ToList(); }

        // ---------- instalações anteriores ----------
        const string Caches = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\"; const string Flag = "StateFlags0713";
        static Item OldWindows(Roots r, CancellationToken ct)
        {
            if (!r.Admin) return null; var l = new List<Item>(); string old = Path.Combine(r.Sys, "Windows.old");
            var tmp = new[] { "$Windows.~BT", "$Windows.~WS" }.Select(x => Path.Combine(r.Sys, x)).Where(Directory.Exists).ToList(); bool busy = System.Diagnostics.Process.GetProcessesByName("SetupHost").Length > 0;
            if (Directory.Exists(old))
            {
                bool mine = OldPersonal(old, ct); int age = (int)(DateTime.Now - Directory.GetCreationTime(old)).TotalDays;
                l.Add(One("Windows anterior (Windows.old)", mine ? "Atenção: há arquivos pessoais da instalação antiga aqui dentro. Confira antes de marcar" : age <= 10 ? "Depois disso não será possível voltar à versão anterior do Windows" : "Sobra da atualização do Windows", Size(old, ct), !mine, (g, c, s) => DiskCleanup("Previous Installations", new[] { old }, g, c)));
            }
            // Uma atualização pode estar sendo preparada nestas pastas: só entram paradas há 10 dias.
            if (tmp.Count > 0 && !busy && tmp.All(d => (DateTime.Now - Directory.GetLastWriteTime(d)).TotalDays > 10)) l.Add(One("Arquivos de instalação do Windows", "Usados pela última atualização de versão", tmp.Sum(d => Size(d, ct)), true, (g, c, s) => DiskCleanup("Temporary Setup Files", tmp, g, c)));
            l.RemoveAll(i => i.Bytes == 0); return Cat("Arquivos de instalações anteriores do Windows", "Removidos pela Limpeza de Disco do próprio Windows", l);
        }
        public static bool OldPersonal(string old, CancellationToken ct)
        {
            string u = Path.Combine(old, "Users"); if (!Directory.Exists(u)) return false; string[] ds; try { ds = Directory.GetDirectories(u); } catch { return true; }
            foreach (var d in ds.Where(x => !Regex.IsMatch(Path.GetFileName(x), "^(Public|Default|All Users|Default User)$", RegexOptions.IgnoreCase))) foreach (var s in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "OneDrive" }) { string x = Path.Combine(d, s); if (!Directory.Exists(x)) continue; try { Directory.GetFileSystemEntries(x); } catch { return true; } /* não deu para olhar: na dúvida, há */ if (Walk(Path.Combine(d, s), ct).Any(f => !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) && f.Extension.ToLowerInvariant() != ".lnk")) return true; }
            return false;
        }
        /// <summary>A pasta pertence ao instalador do Windows e tem junções para pastas atuais: quem apaga é a ferramenta do sistema.</summary>
        static long DiskCleanup(string handler, IList<string> dirs, Action<string> log, CancellationToken ct)
        {
            string key = Caches + handler; if (RegFix.Open(key) == null) throw new Exception("a Limpeza de Disco do Windows não oferece este item"); long before = dirs.Sum(d => Size(d, ct));
            if (Util.Run(Util.Sys("reg.exe"), "add \"" + key + "\" /v " + Flag + " /t REG_DWORD /d 2 /f /reg:64", 15000).Code != 0) throw new Exception("o Windows não aceitou o pedido");
            try { log("  A Limpeza de Disco do Windows está trabalhando. Pode levar alguns minutos."); Util.Run(Util.Sys("cleanmgr.exe"), "/sagerun:713", 0, null, null, ct); }
            finally { Util.Run(Util.Sys("reg.exe"), "delete \"" + key + "\" /v " + Flag + " /f /reg:64", 15000); }
            long left = dirs.Where(Directory.Exists).Sum(d => Size(d, ct)); if (left > 0) log("  O Windows manteve " + Util.Bytes(left) + "."); return Math.Max(0, before - left);
        }

        // ---------- memória virtual e hibernação ----------
        const string Area = "limpeza", MemKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
        static long SysFile(string root, string name) { try { return new DirectoryInfo(root).GetFiles(name).Sum(f => f.Length); } catch { return 0; } }
        [StructLayout(LayoutKind.Sequential)] struct PerfInfo { public int Size; public UIntPtr Total, Limit, Peak, PhysTotal, PhysFree, Cache, KTotal, KPaged, KNon, Page; public int Handles, Processes, Threads; }
        [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out PerfInfo p, int size);
        [StructLayout(LayoutKind.Sequential)] struct Power { public byte Ac, Flag, Percent, Saver; public int Left, Full; }
        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power p);
        /// <summary>RAM e o máximo de memória que os programas já reservaram desde que o Windows ligou. Zero se não der para medir.</summary>
        static void Commit(out long ram, out long peak) { PerfInfo p; ram = peak = 0; if (!GetPerformanceInfo(out p, Marshal.SizeOf(typeof(PerfInfo)))) return; long pg = (long)p.Page.ToUInt64(); ram = (long)p.PhysTotal.ToUInt64() * pg; peak = (long)p.Peak.ToUInt64() * pg; }
        /// <summary>Na dúvida, há bateria: só o "sem bateria" declarado pelo Windows (128) conta como não.</summary>
        static bool HasBattery() { Power p; return !GetSystemPowerStatus(out p) || p.Flag == 255 || (p.Flag & 128) == 0; }
        /// <summary>O pico de uso cabe na RAM mais o arquivo encolhido, com 20% de folga? Sem medida, não.</summary>
        public static bool Roomy(long ram, long peak, long page) { return ram > 0 && peak > 0 && peak <= (ram + page) * 0.8; }
        static Item Memory(Roots r)
        {
            if (!r.Admin) return null; var l = new List<Item>(); long hib = SysFile(r.Sys, "hiberfil.sys"), page = SysFile(r.Sys, "pagefile.sys");
            if (hib > 0) l.Add(One("Arquivo de hibernação", (r.Battery ? "Em notebook, melhor manter: se a bateria acabar com ele suspenso, o que não foi salvo se perde. " : "O computador deixa de hibernar. ") + "Também desliga a Inicialização Rápida. Dá para desfazer aqui mesmo", hib, !r.Battery, (g, c, s) => { Undo.Do(new[] { new Step { Area = Area, Name = "hibernação desligada", Exe = "powercfg.exe", Args = "/hibernate off", BackExe = "powercfg.exe", BackArgs = "/hibernate on" } }); return Math.Max(0, hib - SysFile(r.Sys, "hiberfil.sys")); }));
            string[] cfg; using (var k = RegFix.Open(MemKey)) cfg = k == null ? null : k.GetValue("PagingFiles") as string[]; const long Min = 4096;
            // Só o ajuste automático do Windows é trocado: um tamanho escolhido por alguém fica como está.
            if (page > (Min << 20) * 2 && cfg != null && cfg.Length == 1 && cfg[0].StartsWith("?:"))
            {
                bool roomy = Roomy(r.Ram, r.Peak, Min << 20); long max = Math.Max(page, r.Ram * 2) >> 20; string file = r.Sys + "pagefile.sys"; Func<string, string> set = v => "add \"" + MemKey + "\" /v PagingFiles /t REG_MULTI_SZ /d \"" + v + "\" /f /reg:64";
                var it = One("Arquivo de memória virtual", roomy ? "Libera até " + Util.Bytes(page - (Min << 20)) + ", mas só depois de reiniciar. Ele encolhe e volta a crescer quando for preciso" : r.Peak > 0 ? "Não compensa: os programas já chegaram a reservar " + Util.Bytes(r.Peak) + ", e este computador tem " + Util.Bytes(r.Ram) + " de RAM. O arquivo cresceria de novo, com risco de travadas" : "Não deu para medir se há folga de memória. Sem ela, o arquivo cresce de novo, com risco de travadas", 0, roomy, (g, c, s) => { Undo.Do(new[] { new Step { Area = Area, Name = "memória virtual encolhida", Exe = "reg.exe", Args = set(file + " " + Min + " " + max), BackExe = "reg.exe", BackArgs = set(@"?:\pagefile.sys") } }); g("  A memória virtual encolhe na próxima vez que o computador reiniciar."); return 0; }); it.Key = "reiniciar"; l.Add(it);
            }
            foreach (var u in Undo.Items(Area)) { string n = (string)u.Tag; l.Add(One(u.Name, n.StartsWith("mem") ? "Vale depois de reiniciar" : "O arquivo volta a ocupar espaço", 0, false, (g, c, s) => { Undo.Back(Area, n); return 0; })); }
            return Cat("Memória virtual e hibernação", "Arquivos grandes que o Windows reserva no disco", l);
        }

        // ---------- pastas pessoais ----------
        // Sem .ts e .mts: também são código TypeScript.
        static readonly HashSet<string> Video = new HashSet<string>(".mp4 .mov .mkv .avi .wmv .webm .m4v .mpg .mpeg .3gp .flv .m2ts .vob".Split(' '), StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> Project = new HashSet<string>(".prproj .aep .drp .kdenlive .wfp .veg .fcpxml .mlt .osp .blend .psd .flp .als".Split(' '), StringComparer.OrdinalIgnoreCase);
        /// <summary>Sinal de que os vídeos da pasta são material de um projeto em edição ou de código.</summary>
        static bool IsProject(FileInfo f) { return Project.Contains(f.Extension) || f.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase) || f.FullName.IndexOf(@"\.git\", StringComparison.OrdinalIgnoreCase) >= 0; }
        static bool Shortcut(FileInfo f) { string x = f.Extension.ToLowerInvariant(); return x == ".lnk" || x == ".url" || f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase); }
        public static List<Item> Personal(Roots r, CancellationToken ct)
        {
            Func<FileInfo, bool> any = f => !CloudOnly(f), vid = f => !CloudOnly(f) && Video.Contains(f.Extension); var media = new List<Item>();
            var shots = Folder(r, r.Shots, any, true, ct); if (shots.Count > 0) { long n = shots.Sum(i => i.Bytes); var acts = shots.Select(i => (Act)i.Tag).ToList(); var it = One("Capturas de tela", Where(r.Shots), n, true, (g, c, s) => acts.Sum((Act a) => a(g, c, s))); it.Personal = true; media.Add(it); }
            media.AddRange(Folder(r, r.Videos, vid, true, ct));
            return new List<Item> {
                Cat("Área de Trabalho", Where(r.Desktop) + ". Os atalhos ficam", Folder(r, r.Desktop, any, false, ct)), Cat("Documentos", Where(r.Docs), Folder(r, r.Docs, any, false, ct)),
                Cat("Downloads", Where(r.Downloads), Folder(r, r.Downloads, any, false, ct)), Cat("Screenshots e vídeos", "Capturas de tela e vídeos da pasta Vídeos" + (Cloudy(r.Shots) || Cloudy(r.Videos) ? ". Há itens no OneDrive: apagar aqui apaga também na nuvem" : ""), media) };
        }
        static bool Cloudy(string p) { return p != null && p.IndexOf(@"\OneDrive", StringComparison.OrdinalIgnoreCase) >= 0; }
        static string Where(string p) { return p == null ? "" : p + (Cloudy(p) ? ". Está no OneDrive: apagar aqui apaga também na nuvem" : ""); }
        static List<Item> Folder(Roots r, string dir, Func<FileInfo, bool> ok, bool on, CancellationToken ct)
        {
            var l = new List<Item>(); if (string.IsNullOrEmpty(dir)) return l; var root = new DirectoryInfo(dir);
            // Uma pasta pessoal apontada para a raiz do disco ou para o próprio perfil abrangeria coisa demais.
            if (!root.Exists || root.Parent == null || Under(r.Profile, dir) || Leads(root)) return l; FileSystemInfo[] all; try { all = root.GetFileSystemInfos(); } catch { return l; }
            foreach (var e in all)
            {
                ct.ThrowIfCancellationRequested(); string p = e.FullName; if (e is FileInfo && Shortcut((FileInfo)e) || Under(Util.BaseDir, p) || r.All.Any(x => Under(x, p)) || Leads(e)) continue; // o próprio NetGrid e outras pastas conhecidas
                long n = 0; bool some = false, proj = false; foreach (var f in e is DirectoryInfo ? Walk(p, ct) : new[] { (FileInfo)e }) { if (on && !proj) proj = IsProject(f); if (ok(f)) try { n += f.Length; some = true; } catch { } }
                if (!some) continue; var x0 = e; l.Add(new Item { Key = p, Name = e.Name, Detail = proj ? "Pasta com um projeto dentro: os vídeos podem fazer parte dele. Marque só se tiver certeza" : e is DirectoryInfo ? "Pasta" : "", Bytes = n, Checked = on && !proj, Manual = proj, Personal = true, Tag = (Act)((g, c, s) => { int kept = 0; long b = Remove(x0, ok, c, s, ref kept); if (kept > 0) g("  " + x0.Name + ": " + kept + " em uso ou protegidos foram mantidos"); return b; }) });
            }
            l = l.OrderByDescending(i => i.Bytes).ToList(); if (l.Count <= 40) return l; var held = l.Skip(39).Where(i => i.Manual).ToList(); l.RemoveAll(held.Contains); if (l.Count <= 40) { l.AddRange(held); return l; } // projetos nunca entram no grupo dos menores
            var rest = l.Skip(39).ToList(); l = l.Take(39).ToList(); l.Add(new Item { Key = dir + "|", Name = "Outros " + rest.Count + " itens menores", Detail = "", Bytes = rest.Sum(i => i.Bytes), Checked = on, Personal = true, Tag = (Act)((g, c, s) => rest.Sum((Item i) => ((Act)i.Tag)(g, c, s))) }); l.AddRange(held); return l;
        }

        // ---------- ferramentas de desenvolvimento ----------
        /// <summary>
        /// Lista fechada: só pastas que cada ferramenta recria sozinha. Conversas, memórias, configurações, histórico de edição e
        /// arquivos não salvos ficam em outras pastas e nunca entram.
        /// </summary>
        public static Item DevTools(Roots r, Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); Func<string, string, string> L = (a, b) => Path.Combine(a, b);
            Action<string, string, IEnumerable<string>, bool, int> add = (name, note, dirs, whole, hours) =>
            {
                var ds = dirs.SelectMany(d => new[] { d, d + Doomed }).Where(Directory.Exists).ToList(); long n = 0; if (ds.Count == 0) return; var t = new Maintenance.Target { Dirs = ds, MinHours = hours };
                n = whole ? ds.Sum(d => Size(d, ct)) : ds.SelectMany(d => Walk(d, ct)).Where(f => Maintenance.Old(f, hours)).Sum(f => { try { return f.Length; } catch { return 0L; } }); if (n == 0) return;
                l.Add(One(name, note, n, true, (g, c, s) => whole ? ds.Where(d => !d.EndsWith(Doomed)).Concat(ds.Where(d => d.EndsWith(Doomed)).Select(d => d.Substring(0, d.Length - Doomed.Length))).Distinct().Sum((string d) => RemoveWhole(d, g, c, s)) : Maintenance.CleanTarget(t, g, c, s)));
            };
            string again = "A ferramenta baixa ou recria o que precisar"; var web = new[] { "Cache", "CachedData", "CachedExtensionVSIXs", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", "logs" };
            foreach (var e in new[] { "Code|Visual Studio Code", "Code - Insiders|VS Code Insiders", "Antigravity|Antigravity", "Cursor|Cursor", "Windsurf|Windsurf", "Kiro|Kiro", "Trae|Trae", "VSCodium|VSCodium", "ai.opencode.desktop|OpenCode (aplicativo)" }) { var q = e.Split('|'); add(q[1], "Cache e registros. Projetos, conversas, extensões e configurações ficam", web.Select(w => L(L(r.Roaming, q[0]), w)), false, 0); }
            var app = new List<string> { L(r.Roaming, "Claude") }; try { app.AddRange(Directory.GetDirectories(L(r.Local, "Claude-Data"))); } catch { } add("Claude (aplicativo)", "Cache e registros. Conversas, sessões e configurações ficam", app.SelectMany(a => web.Select(w => L(a, w))), false, 0);
            // Ao lado da imagem fica sessiondata.vhdx, com o trabalho das sessões: só a imagem, que vem pronta da internet, entra, e desmarcada.
            var vm = app.Select(a => L(a, "vm_bundles")).Where(Directory.Exists).SelectMany(d => Walk(d, ct)).Where(f => f.Name == "rootfs.vhdx" || f.Name == "rootfs.vhdx.zst").ToList(); if (vm.Count > 0) l.Add(One("Claude (aplicativo): máquina virtual do Cowork", "O Cowork só volta a funcionar depois que o Claude baixar tudo de novo. Marque se você não usa o Cowork, com o Claude fechado", vm.Sum(f => f.Length), false, (g, c, s) => { int kept = 0; long n = 0; foreach (var f in vm) n += Remove(f, null, c, s, ref kept); if (kept > 0) g("  A máquina virtual está em uso: feche o Claude e tente de novo"); return n; }));
            add("Claude Code: registros", "Registros técnicos com mais de 24 horas. Conversas e memórias ficam", new[] { L(r.Local, @"claude-cli-nodejs\Cache"), L(r.Profile, @".claude\debug") }, false, 24); OldClaude(r, l);
            add("Codex: cache", "Conversas, memórias e imagens geradas ficam", new[] { L(r.Profile, @".codex\cache"), L(r.Profile, @".codex\log") }, true, 0);
            add("OpenCode: cache e registros", "As conversas ficam", new[] { L(r.Profile, @".cache\opencode"), L(r.Profile, @".local\share\opencode\log") }, true, 0);
            Func<string, string[], IEnumerable<string>> each = (root, subs) => { try { return Directory.GetDirectories(root).SelectMany(d => subs.Select(s => L(d, s))); } catch { return new string[0]; } };
            add("Visual Studio: cache", again, each(L(r.Local, @"Microsoft\VisualStudio"), new[] { "ComponentModelCache" }).Concat(new[] { L(r.Local, @"Microsoft\WebsiteCache") }), true, 0);
            add("JetBrains e Android Studio: cache", "Os projetos serão indexados de novo ao abrir", each(L(r.Local, "JetBrains"), new[] { "caches", "log" }).Concat(each(L(r.Local, "Google"), new[] { "caches", "log" }).Where(d => d.IndexOf(@"\AndroidStudio", StringComparison.OrdinalIgnoreCase) >= 0)), true, 0);
            foreach (var p in new[] { @"npm (Node.js)|L|npm-cache\_cacache;npm-cache\_npx;npm-cache\_logs", @"Yarn e pnpm|L|Yarn\Cache;pnpm-cache", @"pip (Python)|L|pip\cache", @"uv (Python)|L|uv\cache", @"NuGet (.NET)|L|NuGet\v3-cache;NuGet\plugins-cache", @"Pacotes do NuGet (.NET)|P|.nuget\packages", @"Gradle (Android e Java)|P|.gradle\caches", @"Cargo (Rust)|P|.cargo\registry\cache;.cargo\registry\src", @"Go|L|go-build" })
            { var q = p.Split('|'); add(q[0] + (q[0].StartsWith("Pacotes") ? "" : ": cache de pacotes"), "Os pacotes são baixados de novo quando um projeto precisar", q[2].Split(';').Select(x => L(q[1] == "L" ? r.Local : r.Profile, x)), true, 0); }
            l.AddRange(Repos(r, log, ct));
            return Cat("Ferramentas de desenvolvimento", "Caches e cópias de trabalho que podem ser refeitos. O que tem alteração pendente fica", l);
        }
        /// <summary>O atualizador do Claude Code guarda versões anteriores inteiras. A mais nova sempre fica.</summary>
        static void OldClaude(Roots r, List<Item> l)
        {
            var old = new List<FileInfo>(); var d = new DirectoryInfo(Path.Combine(r.Profile, @".local\share\claude\versions")); Version v; if (d.Exists && !Leads(d)) old.AddRange(d.GetFiles().Where(f => Version.TryParse(f.Name, out v)).OrderByDescending(f => Version.Parse(f.Name)).Skip(1));
            d = new DirectoryInfo(Path.Combine(r.Profile, @".local\bin")); if (d.Exists) old.AddRange(d.GetFiles("claude.exe.old.*")); if (old.Count == 0) return;
            l.Add(One("Claude Code: versões antigas", "A versão mais nova fica", old.Sum(f => f.Length), true, (g, c, s) => { int kept = 0; long n = 0; foreach (var f in old) n += Remove(f, null, c, s, ref kept); return n; }));
        }

        // ---------- repositórios Git ----------
        static readonly string[] Trees = { @"\.codex\worktrees\", @"\.claude\worktrees\", @"\.cursor\worktrees\", @"\.windsurf\worktrees\", @"\.opencode\worktrees\", @"\.local\share\opencode\worktree\", @"\.local\share\opencode\repos\" };
        static readonly HashSet<string> SkipDirs = new HashSet<string>(new[] { "node_modules", "AppData", "$RECYCLE.BIN", "venv", "__pycache__" }, StringComparer.OrdinalIgnoreCase);
        /// <summary>Pastas ignoradas pelo Git que qualquer projeto refaz. Outro arquivo ignorado (um .env, um banco local) impede a remoção.</summary>
        static readonly HashSet<string> Remade = new HashSet<string>(new[] { "node_modules", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".venv", "venv", ".next", ".nuxt", ".turbo", ".parcel-cache", ".svelte-kit", ".gradle", ".dart_tool", "obj", ".DS_Store", "Thumbs.db" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>Procura repositórios no perfil. Nas pastas ocultas, só olha onde as ferramentas criam cópias de trabalho.</summary>
        public static List<string> FindRepos(Roots r, CancellationToken ct)
        {
            var found = new List<string>(); var st = new Stack<Tuple<string, int>>(); st.Push(Tuple.Create(r.Profile, 0)); foreach (var t in Trees) st.Push(Tuple.Create(Path.Combine(r.Profile, t.Trim('\\')), 4));
            while (st.Count > 0)
            {
                ct.ThrowIfCancellationRequested(); var c = st.Pop(); var d = new DirectoryInfo(c.Item1); if (!d.Exists || Leads(d)) continue;
                if (c.Item2 > 0 && (File.Exists(Path.Combine(d.FullName, ".git")) || Directory.Exists(Path.Combine(d.FullName, ".git")))) { found.Add(d.FullName); foreach (var t in Trees.Take(5)) st.Push(Tuple.Create(Path.Combine(d.FullName, t.Trim('\\')), 4)); continue; }
                if (c.Item2 >= 6) continue; DirectoryInfo[] ds; try { ds = d.GetDirectories(); } catch { continue; } foreach (var s in ds) if (!s.Name.StartsWith(".") && !s.Name.StartsWith("OneDrive") /* conferir baixaria arquivos da nuvem */ && !SkipDirs.Contains(s.Name)) st.Push(Tuple.Create(s.FullName, c.Item2 + 1));
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        static bool ToolCopy(string dir) { return Trees.Any(t => (dir + "\\").IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0); }

        static IEnumerable<Item> Repos(Roots r, Action<string> log, CancellationToken ct)
        {
            var ok = new List<Item>(); int held = 0, blind = 0; var repos = FindRepos(r, ct).Where(d => !Under(Util.BaseDir, d)).ToList(); if (repos.Count == 0) return ok; string none;
            if (Git(null, "--version", ct, out none) != 0) { log("O Git não foi encontrado: os repositórios ficam como estão, porque não dá para conferir se há alterações."); return ok; }
            Parallel.ForEach(repos, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, dir =>
            {
                string why = Pending(dir, r.IdleDays, ct); if (why == Unsure) { Interlocked.Increment(ref blind); return; } if (why != null) { Interlocked.Increment(ref held); return; } bool tool = ToolCopy(dir); long n = Size(dir, ct);
                var it = One((tool ? "Cópia de trabalho: " : "Projeto: ") + Path.GetFileName(dir), dir + (tool ? ". Sem alterações pendentes e parada há mais de " + r.IdleDays + " dias. O histórico do Git e as conversas ficam" : ". Sem alterações pendentes, pela última sincronização. Marque só se quiser apagar o projeto deste computador"), n, tool, (g, c, s) =>
                {
                    string now = Pending(dir, r.IdleDays, c); if (now != null) { g("  Mantido: " + dir + " (" + now + ")"); return 0; } // pode ter mudado desde a busca
                    string common = null, o; if (File.Exists(Path.Combine(dir, ".git")) && Git(dir, "rev-parse --path-format=absolute --git-common-dir", c, out o) == 0) common = o.Trim();
                    long b = RemoveWhole(dir, g, c, s); if (Directory.Exists(dir)) return b; if (common != null) Git(common, "worktree remove \"" + dir + "\"", CancellationToken.None, out o); // tira a cópia do registro do repositório principal
                    try { string up = Path.GetDirectoryName(dir); if (tool && ToolCopy(up) && !Directory.EnumerateFileSystemEntries(up).Any()) Directory.Delete(up); } catch { } return b;
                }); it.Personal = !tool; lock (ok) ok.Add(it);
            });
            if (held > 0) log(held + (held == 1 ? " repositório Git foi mantido" : " repositórios Git foram mantidos") + ": têm alterações pendentes, commits não enviados, arquivos que só existem neles ou uso recente."); if (blind > 0) log("Não foi possível conferir " + blind + (blind == 1 ? " repositório, que fica como está." : " repositórios, que ficam como estão.")); return ok;
        }

        /// <summary>Executa o Git sem elevação: a configuração de um repositório pode mandar executar programas.</summary>
        static int Git(string dir, string args, CancellationToken ct, out string text)
        {
            string a = "--no-optional-locks -c core.fsmonitor=false -c core.hooksPath=NUL -c core.quotePath=false -c core.longpaths=true " + (dir == null ? "" : "-C \"" + dir + "\" ") + args; text = "";
            if (a.IndexOf('%') >= 0) return -1; // o interpretador de comandos trocaria o nome
            try { if (Util.IsAdmin) return Unelevated.Run("git " + a, ct, out text); var r = Util.Run("git.exe", a, 60000, System.Text.Encoding.UTF8, null, ct); text = r.Out; return r.Code; } catch (OperationCanceledException) { throw; } catch { return -1; }
        }

        const string Unsure = "não foi possível conferir";
        /// <summary>Diz por que o repositório precisa ficar. null = tudo o que há nele também existe em outro lugar. Na dúvida, ele fica.</summary>
        public static string Pending(string dir, int idleDays, CancellationToken ct)
        {
            string o; bool linked = File.Exists(Path.Combine(dir, ".git"));
            if (Git(dir, "rev-parse --path-format=absolute --git-dir --show-toplevel", ct, out o) != 0) return Unsure; var top = o.Split('\n').Select(x => x.Trim().Replace('/', '\\')).ToArray(); if (top.Length < 2 || !top[1].TrimEnd('\\').Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return Unsure; string gd = top[0];
            if (File.Exists(Path.Combine(dir, ".gitmodules")) || linked && gd.IndexOf(@"\worktrees\", StringComparison.OrdinalIgnoreCase) < 0) return "usa submódulos";
            foreach (var f in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "BISECT_LOG", "index.lock", "locked", "rebase-merge", "rebase-apply" }) if (File.Exists(Path.Combine(gd, f)) || Directory.Exists(Path.Combine(gd, f))) return "operação em andamento ou cópia travada";
            var last = new[] { "HEAD", "index", @"logs\HEAD", "FETCH_HEAD" }.Select(f => Path.Combine(gd, f)).Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.UtcNow).Max(); if ((DateTime.UtcNow - last).TotalDays < idleDays) return "uso recente";

            if (Git(dir, "status --porcelain=v1 --untracked-files=all --ignored=matching --ignore-submodules=none", ct, out o) != 0) return Unsure;
            foreach (var line in o.Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x != "")) { if (!line.StartsWith("!! ")) return "alterações pendentes"; if (!line.Substring(3).Trim('"').Split('/').Any(Remade.Contains)) return "arquivos fora do controle do Git"; }
            if (Git(dir, "ls-files -v", ct, out o) != 0) return Unsure; if (o.Split('\n').Any(x => x.Trim() != "" && !x.StartsWith("H "))) return "alterações ocultas do Git"; // assume-unchanged e skip-worktree
            if (linked) { return Git(dir, "for-each-ref --count=1 --contains HEAD", ct, out o) == 0 && Regex.IsMatch(o.Trim(), "^[0-9a-f]{40,64} ") ? null : "commits que só existem aqui"; }
            string wt = Path.Combine(gd, "worktrees"); if (Directory.Exists(wt) && Directory.EnumerateFileSystemEntries(wt).Any()) return "outras cópias dependem dele";
            if (Git(dir, "remote", ct, out o) != 0 || o.Trim() == "") return "não tem cópia em servidor"; if (Git(dir, "rev-list -n 1 HEAD --all --not --remotes", ct, out o) != 0) return Unsure; return o.Trim() == "" ? null : "commits ou stash não enviados";
        }

        // ---------- executar ----------
        static double Free() { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Sum(d => (double)d.TotalFreeSpace); }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            double before = Free(); long all = Math.Max(1, sel.SelectMany(c => c.Items).Where(i => i.Checked).Sum(i => i.Bytes)), done = 0, shown = 0; var s = new Summary(); bool later = false;
            Action<long> step = n => { done += n; if (done - shown > all / 200) { shown = done; Maintenance.Progress(Math.Min(99, 100.0 * done / all)); } };
            foreach (var c in sel)
            {
                long sum = 0; log(c.Name); foreach (var i in c.Items.Where(x => x.Checked && x.Tag is Act))
                {
                    ct.ThrowIfCancellationRequested(); try { long n = ((Act)i.Tag)(log, ct, step); sum += n; later |= i.Key == "reiniciar"; if (n > 0) { log("  " + i.Name + ": " + Util.Bytes(n)); if (sel.Count == 1) s.Lines.Add(Tuple.Create(i.Name, Util.Bytes(n))); } } catch (OperationCanceledException) { throw; } catch (Exception e) { log("  Não foi possível limpar " + i.Name + ": " + e.Message); }
                }
                if (sum > 0 && sel.Count > 1) s.Lines.Add(Tuple.Create(c.Name, Util.Bytes(sum))); s.Gain += sum;
            }
            // Arquivos ligados a mais de um lugar e gravações de outros programas fazem a soma diferir do disco: vale o menor número.
            double after = Free(); if (s.Gain > 100 << 20) s.Gain = Math.Min(s.Gain, Math.Max(0, after - before)); s.Title = "Limpeza concluída"; s.Label = "recuperados no disco"; s.FreeBefore = before; s.FreeAfter = after; s.Total = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Sum(d => (double)d.TotalSize);
            s.Note = later ? "Reinicie o computador para a memória virtual encolher." : null; log("Espaço recuperado: " + Util.Bytes(s.Gain)); Maintenance.Done(s);
        }

        // ---------- textos da tela ----------
        static IEnumerable<Item> Mine(List<Item> sel) { return sel.SelectMany(c => c.Items).Where(i => i.Checked && i.Personal); }
        public static string Ask(List<Item> sel)
        {
            string t = "Os itens marcados serão apagados definitivamente, sem passar pela Lixeira. Feche os programas abertos para limpar mais."; if (!Mine(sel).Any()) return t;
            return t + "\n\nEntre eles há arquivos pessoais: " + string.Join(", ", sel.Where(c => c.Items.Any(i => i.Checked && i.Personal)).Select(c => c.Name + " (" + Util.Bytes(c.Items.Where(i => i.Checked && i.Personal).Sum(i => i.Bytes)) + ")")) + ". Confira a lista antes de continuar.";
        }
        public static string Word(List<Item> sel) { return Mine(sel).Any() ? "APAGAR" : null; }
        public static DonutData Chart(List<Item> cats) { var on = cats.Select(c => new Slice { Name = c.Name, Value = c.Items.Where(i => i.Checked).Sum(i => (double)i.Bytes) }).ToList(); double n = on.Sum(x => x.Value); return new DonutData(on, Util.Bytes(n), n == 0 ? "nada selecionado" : "a liberar"); }
    }
}
