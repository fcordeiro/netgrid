using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NetGrid
{
    /// <summary>
    /// Camadas além do exame padrão do Defender: liga as proteções que vêm desligadas de fábrica, consulta a reputação
    /// de programas em dezenas de antivírus, acha adware e chama ferramentas especializadas de outros fabricantes.
    /// </summary>
    public static class Shield
    {
        static string Ps(string script, int ms, CancellationToken ct) { string enc = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ErrorActionPreference='Stop'; " + script; var r = Util.Run(Util.Sys(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"" + enc.Replace("\"", "\\\"") + "\"", ms, Encoding.UTF8, null, ct); if (r.Code != 0) throw new Exception((r.Err + r.Out).Trim()); return r.Out; }

        // ---------- blindagem do Defender ----------
        class Rule { public string Name, Detail, Set; public string[] Asr; public bool On; public Func<Dictionary<string, object>, bool> Is; }
        static int N(Dictionary<string, object> d, string k) { object v; int n; return d.TryGetValue(k, out v) && v != null && int.TryParse(v.ToString(), out n) ? n : 0; }
        static readonly Rule[] Rules = {
            new Rule { Name = "Bloquear adware e programas indesejados", Detail = "Barras, otimizadores falsos e instaladores com brinde. É o que mais escapa na configuração de fábrica", Set = "-PUAProtection Enabled", On = true, Is = d => N(d, "PUAProtection") == 1 },
            new Rule { Name = "Análise reforçada na nuvem", Detail = "Arquivos raros são examinados pela Microsoft antes de abrir. Pode segurar um programa novo por alguns segundos", Set = "-CloudBlockLevel High -MAPSReporting Advanced", On = true, Is = d => N(d, "CloudBlockLevel") >= 2 && N(d, "MAPSReporting") == 2 },
            new Rule { Name = "Bloquear sites perigosos em todos os programas", Detail = "Golpes e servidores de malware, não só no Edge", Set = "-EnableNetworkProtection Enabled", On = true, Is = d => N(d, "EnableNetworkProtection") == 1 },
            new Rule { Name = "Bloquear scripts escondidos", Detail = "Scripts embaralhados ou que baixam e abrem programas", Asr = new[] { "5beb7efe-fd9a-4556-801d-275e5ffc04cc", "d3e037e1-3eb8-44c8-a917-57927947596d" }, On = true },
            new Rule { Name = "Bloquear programas vindos de e-mail", Detail = "Anexos executáveis abertos direto do e-mail", Asr = new[] { "be9ba2d9-53ea-4cdc-84e5-9b1eeee46550" }, On = true },
            new Rule { Name = "Impedir que o Office abra programas", Detail = "Barra documentos com vírus. Pode afetar planilhas de empresa com macros", Asr = new[] { "d4f940ab-401b-4efc-aadc-ad5f3c50688a", "3b576869-a4ec-4529-8536-b80a7769e899", "75668c1f-73b5-4cf0-bb93-3ecf5cb7cc84", "92e97fa1-2edf-4476-bdd6-9dd0b4dddc7b", "26190899-1602-49e8-8b27-eb1d0a1ce869" }, On = false },
            new Rule { Name = "Proteger as senhas do Windows", Detail = "Impede programas de lerem as senhas guardadas na memória", Asr = new[] { "9e6c4e1f-7d60-472f-ba1a-a39ef669e4b2" }, On = true },
            new Rule { Name = "Bloquear as portas de entrada de rootkits", Detail = "Drivers com falhas conhecidas e gatilhos ocultos do WMI", Asr = new[] { "56a863a9-875e-4185-98a7-b882c64b5ce5", "e6db77e5-3df2-4cf1-b95a-636979351e5b" }, On = true },
            new Rule { Name = "Proteção avançada contra sequestro de dados", Detail = "Barra programas que se comportam como ransomware. Pode bloquear programas pouco conhecidos", Asr = new[] { "c1db55ab-c21a-4637-bb3f-a12568109d35" }, On = true },
            new Rule { Name = "Bloquear programas sem assinatura no pendrive", Detail = "Atenção: bloqueia também o NetGrid quando ele é aberto do pendrive", Asr = new[] { "b2b3f03d-6a65-4f7b-a9c7-1c7ef74a9ba4" }, On = false },
            new Rule { Name = "Trancar Documentos, Fotos e Área de Trabalho", Detail = "Só programas confiáveis gravam nessas pastas. Muito forte, mas alguns programas e jogos param de salvar", Set = "-EnableControlledFolderAccess Enabled", On = false, Is = d => N(d, "EnableControlledFolderAccess") == 1 } };
        public static int[] Score = { 0, 0 };
        static string Saved { get { return Path.Combine(RegFix.Folder, "defender-original.json"); } }
        static Dictionary<string, object> Prefs(CancellationToken ct) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Ps("Get-MpPreference | Select-Object @{n='PUAProtection';e={[int]$_.PUAProtection}},@{n='CloudBlockLevel';e={[int]$_.CloudBlockLevel}},@{n='MAPSReporting';e={[int]$_.MAPSReporting}},@{n='EnableNetworkProtection';e={[int]$_.EnableNetworkProtection}},@{n='EnableControlledFolderAccess';e={[int]$_.EnableControlledFolderAccess}},@{n='Asr';e={$p=$_; $i=0; @($p.AttackSurfaceReductionRules_Ids | Where-Object {$_} | ForEach-Object { $_ + '=' + [int]@($p.AttackSurfaceReductionRules_Actions)[$i++] }) -join ';'}} | ConvertTo-Json -Compress", 60000, ct)); }
        static Dictionary<string, int> Asr(Dictionary<string, object> d) { object v; var r = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); if (d.TryGetValue("Asr", out v) && v is string) foreach (var x in ((string)v).Split(';')) { var p = x.Split('='); int n; if (p.Length == 2 && int.TryParse(p[1], out n)) r[p[0]] = n; } return r; }
        static bool Active(Rule r, Dictionary<string, object> d) { if (r.Asr == null) return r.Is(d); var a = Asr(d); return r.Asr.All(x => { int n; return a.TryGetValue(x, out n) && n == 1; }); }
        public static List<Item> HardenList(Action<string> log, CancellationToken ct)
        {
            string av = Threats.AntivirusName(); if (av != null && !av.Contains("Defender")) throw new Exception("Este computador usa " + av + ". A blindagem vale só para o Microsoft Defender."); var d = Prefs(ct); var l = Rules.Select(r => { bool on = Active(r, d); return new Item { Key = "r", Name = (on ? "Ligado: " : "") + r.Name, Detail = r.Detail, Tag = r, Locked = on, Checked = !on && r.On }; }).ToList(); Score = new[] { l.Count(i => i.Locked), l.Count };
            if (File.Exists(Saved)) l.Add(new Item { Key = "undo", Name = "Voltar ao que era antes do NetGrid", Detail = "Desfaz a blindagem. Os outros itens marcados são ignorados", Checked = false }); return l.OrderBy(i => i.Locked).ToList();
        }
        public static void HardenRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            if (sel.Any(i => i.Key == "undo"))
            {
                RegFix.Secure(RegFix.Folder); var o = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Saved)); Ps(Undo(o, Asr(Prefs(ct))), 120000, ct); File.Delete(Saved); log("O Defender voltou à configuração anterior."); return;
            }
            RegFix.Secure(RegFix.Folder); var before = Prefs(ct); if (!File.Exists(Saved)) File.WriteAllText(Saved, new JavaScriptSerializer().Serialize(before)); log("Configuração atual guardada."); int n = 0;
            foreach (var i in sel) { ct.ThrowIfCancellationRequested(); var r = (Rule)i.Tag; try { Ps(r.Asr == null ? "Set-MpPreference " + r.Set : string.Join("; ", r.Asr.Select(x => "Add-MpPreference -AttackSurfaceReductionRules_Ids " + x + " -AttackSurfaceReductionRules_Actions Enabled")), 60000, ct); } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Recusado: " + r.Name + ". " + e.Message.Split('\n')[0]); } Maintenance.Progress(90.0 * ++n / sel.Count); }
            var after = Prefs(ct); foreach (var i in sel) log((Active((Rule)i.Tag, after) ? "Ligado: " : "Não foi aceito pelo Windows: ") + i.Name);
        }
        /// <summary>Comandos que devolvem a configuração guardada. Regras que não existiam antes são removidas.</summary>
        static string Undo(Dictionary<string, object> o, Dictionary<string, int> now)
        {
            var was = Asr(o); var s = new StringBuilder("Set-MpPreference -PUAProtection " + N(o, "PUAProtection") + " -CloudBlockLevel " + N(o, "CloudBlockLevel") + " -MAPSReporting " + N(o, "MAPSReporting") + " -EnableNetworkProtection " + N(o, "EnableNetworkProtection") + " -EnableControlledFolderAccess " + N(o, "EnableControlledFolderAccess"));
            foreach (var id in Rules.Where(r => r.Asr != null).SelectMany(r => r.Asr)) { int a; if (was.TryGetValue(id, out a)) s.Append("; Add-MpPreference -AttackSurfaceReductionRules_Ids " + id + " -AttackSurfaceReductionRules_Actions " + a); else if (now.ContainsKey(id)) s.Append("; Remove-MpPreference -AttackSurfaceReductionRules_Ids " + id); } return s.ToString();
        }

        // ---------- reputação ----------
        [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)] static extern int DnsQuery_W(string name, short type, int opt, IntPtr extra, out IntPtr res, IntPtr r);
        [DllImport("dnsapi.dll")] static extern void DnsRecordListFree(IntPtr p, int t);
        /// <summary>Porcentagem de antivírus que reconhecem o arquivo como malware, pela Team Cymru. −1 = desconhecido; −2 = sem resposta. Só a impressão digital do arquivo sai do computador.</summary>
        public static int Known(string sha1)
        {
            int st; var l = Txt(sha1.ToLowerInvariant() + ".malware.hash.cymru.com", 8, out st); if (st == 9003 || st == 9501) return -1; if (st != 0) return -2;
            foreach (string t in l) { var m = Regex.Match(t, @"^\s*\d{8,}\s+(\d{1,3})\s*$"); if (m.Success) return int.Parse(m.Groups[1].Value); } return -1;
        }
        /// <summary>Registros TXT de um nome, pelo DNS do Windows. Estado: 0 = achou, 9003 ou 9501 = não existe, outro = sem resposta.</summary>
        internal static List<string> Txt(string name, int opt, out int st)
        {
            var l = new List<string>(); IntPtr p; st = DnsQuery_W(name, 16, opt, IntPtr.Zero, out p, IntPtr.Zero); if (st != 0) return l;
            try { for (IntPtr q = p; q != IntPtr.Zero; q = Marshal.ReadIntPtr(q)) { if (Marshal.ReadInt16(q, IntPtr.Size * 2) != 16) continue; int b = IntPtr.Size * 2 + 16; if (Marshal.ReadInt32(q, b) >= 1) l.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(q, b + IntPtr.Size)) ?? ""); } return l; } finally { DnsRecordListFree(p, 1); }
        }
        static string Sha1(string f) { using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var h = SHA1.Create()) return string.Concat(h.ComputeHash(s).Select(b => b.ToString("x2"))); }
        public static List<Item> Reputation(Action<string> log, CancellationToken ct)
        {
            log("Listando programas em uso, que iniciam sozinhos e baixados"); var en = Threats.Everything(ct); foreach (var d in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Path.GetTempPath(), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) }) { int n = 0; foreach (var f in Maintenance.Files(d, "*", true, ct)) { if (++n > 80000) break; if (Regex.IsMatch(f.Extension, @"^\.(exe|scr|msi|dll)$", RegexOptions.IgnoreCase) && !en.Any(e => f.FullName.Equals(e.File, StringComparison.OrdinalIgnoreCase))) { en.Add(new Threats.Entry { Where = "Arquivo", Name = f.Name, Cmd = "", File = f.FullName }); if (en.Count > 3000) break; } } }
            var files = en.Where(e => e.File != null && File.Exists(e.File)).GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList(); Maintenance.Progress(10); log("Conferindo a assinatura digital de " + files.Count + " arquivos"); var sig = Threats.Unsigned(files.Select(e => e.File), ct); var ask = files.Where(e => sig.Contains(e.File)).ToList(); log("Consultando a reputação de " + ask.Count + " arquivos sem assinatura válida"); int done = 0, mute = 0; var l = new List<Item>();
            Parallel.ForEach(ask, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, e => { try { if (new FileInfo(e.File).Length < 400L << 20) { string id = Sha1(e.File); int k = Known(id); for (int t = 0; t < 2 && k == -2; t++) { Thread.Sleep(700); k = Known(id); } if (k == -2) Interlocked.Increment(ref mute); if (k >= 0) lock (l) l.Add(new Item { Name = e.Name, Detail = e.Where + ": " + k + "% dos antivírus consultados o reconhecem como malware. " + e.File, Sev = k >= 15 ? Sev.Crit : Sev.Warn, Checked = k >= 15, Tag = e, Bytes = 1 }); } } catch (IOException) { } catch (UnauthorizedAccessException) { } Maintenance.Progress(80 + 20.0 * Interlocked.Increment(ref done) / Math.Max(1, ask.Count)); });
            if (mute > 0) log(mute + " consultas ficaram sem resposta. Confira a internet e repita."); int c = l.Count(i => i.Sev == Sev.Crit), w = l.Count - c; Maintenance.Found(w, c, l.Count == 0 ? (mute > ask.Count / 2 && ask.Count > 0 ? "Sem resposta do serviço" : "Nenhum arquivo é conhecido como malware") : l.Count == 1 ? "1 arquivo conhecido como malware" : l.Count + " arquivos conhecidos como malware"); return l.OrderByDescending(i => i.Sev).ToList();
        }
        public static void ReputationRun(List<Item> sel, Action<string> log, CancellationToken ct) { Threats.Treat(sel, log, ct); foreach (var i in sel) { string f = ((Threats.Entry)i.Tag).File; if (!File.Exists(f)) continue; try { Quarantine.Put(f, "Reputação ruim"); log("Em quarentena: " + f); } catch (Exception e) { log("Não foi possível isolar " + f + ": " + e.Message); } } }

        // ---------- adware ----------
        static readonly string[] Browsers = { @"Google\Chrome", @"Microsoft\Edge", @"BraveSoftware\Brave" };
        static readonly Regex Pup = new Regex(@"^(reimage|restoro|segurazo|s?antivirus? \(segurazo|webdiscover|wave browser|onelaunch|mypc ?backup|pc accelerate|pc speed ?up|slimcleaner|driver ?(updater|tonic|support)|advanced (system optimizer|pc care)|one ?system ?care|byte ?fence|babylon( toolbar| object| chrome|$)|conduit|delta (toolbar|search)|ask toolbar|search protect|mindspark|hao123|baidu pc faster|opencandy|crossrider|relevantknowledge|webcompanion|web companion|lavasoft web companion|yontoo|iminent|weatherbug|pcappstore|pc app store|shopperz|superfish|browser ?assistant|clean ?master|mackeeper|total ?av web)", RegexOptions.IgnoreCase);
        class Link { public string File; }
        public static bool BadLink(string exe, string args) { return Regex.IsMatch(Path.GetFileName(exe ?? ""), @"^(chrome|msedge|brave|firefox|opera|iexplore)\.exe$", RegexOptions.IgnoreCase) && Regex.IsMatch(Regex.Replace(args ?? "", @"--app=\S+", ""), @"(^|[\s""])(https?://|www\.)|--load-extension|--proxy-server", RegexOptions.IgnoreCase); }
        public static bool IsPup(string name) { return Pup.IsMatch(name ?? ""); }
        public static List<Item> AdwareList(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); var cs = Util.Wmi("SELECT PartOfDomain FROM Win32_ComputerSystem").FirstOrDefault(); bool corp = cs != null && cs.S("PartOfDomain") == "True"; Action<Sev, string, string, object> add = (s, n, d, t) => l.Add(new Item { Name = n, Detail = d, Sev = s, Tag = t, Locked = t == null, Checked = t != null && s >= Sev.Warn && !corp, Bytes = 1 }); string rule = corp ? " Este computador é de uma empresa: pode ser regra dela." : " Em computador de casa, costuma ser obra de adware.";
            log("Conferindo regras impostas aos navegadores");
            foreach (var h in new[] { "HKLM", "HKCU" }) foreach (var b in Browsers.Concat(new[] { @"Mozilla\Firefox" }))
                {
                    string p = h + @"\SOFTWARE\Policies\" + b, nm = b.Split('\\')[1]; using (var k = RegFix.Open(p)) if (k != null) foreach (var v in k.GetValueNames().Where(x => Regex.IsMatch(x, "^(HomepageLocation|NewTabPageLocation|DefaultSearchProvider(SearchURL|Name|Keyword)|ProxyServer|ProxyPacUrl|ProxyMode)$", RegexOptions.IgnoreCase))) add(Sev.Warn, nm + ": " + (v.StartsWith("Proxy") ? "navegação desviada" : v.StartsWith("Default") ? "buscador imposto" : "página inicial imposta"), k.GetValue(v) + "." + rule, new List<RegChange> { new RegChange { Path = p, Value = v } });
                    foreach (var sub in new[] { "ExtensionInstallForcelist", "RestoreOnStartupURLs" }) using (var k = RegFix.Open(p + "\\" + sub)) if (k != null) foreach (var v in k.GetValueNames()) add(Sev.Warn, nm + (sub[0] == 'E' ? ": extensão instalada à força" : ": página aberta à força"), k.GetValue(v) + "." + rule, new List<RegChange> { new RegChange { Path = p + "\\" + sub, Value = v } });
                }
            Maintenance.Progress(20); log("Conferindo atalhos dos navegadores"); string ap = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); foreach (var d in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Path.Combine(ap, @"Microsoft\Internet Explorer\Quick Launch") }) foreach (var f in Maintenance.Files(d, "*.lnk", d.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) < 0, ct)) try { dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic q = sh.CreateShortcut(f.FullName); string t = q.TargetPath, a = q.Arguments; if (BadLink(t, a)) add(Sev.Warn, "Atalho alterado: " + f.Name, "Abre o navegador com: " + a + " (" + f.DirectoryName + ")", new Link { File = f.FullName }); } catch (OperationCanceledException) { throw; } catch { }
            Maintenance.Progress(45); log("Conferindo extensões e avisos dos navegadores"); string loc = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var b in new[] { @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data" }.Select(x => Path.Combine(loc, x)).Where(Directory.Exists)) foreach (var pr in Directory.GetDirectories(b).Where(x => File.Exists(Path.Combine(x, "Preferences"))))
                {
                    ct.ThrowIfCancellationRequested(); string nm = b.Contains("Chrome") ? "Chrome" : b.Contains("Edge") ? "Edge" : "Brave"; var sites = new List<string>(); foreach (var file in new[] { "Preferences", "Secure Preferences" }) try { var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 500 }.DeserializeObject(ReadShared(Path.Combine(pr, file))); var no = Dig(js, "profile", "content_settings", "exceptions", "notifications") as Dictionary<string, object>; if (no != null) foreach (var x in no) if (Convert.ToString(Dig(x.Value, "setting")) == "1") sites.Add(Regex.Replace(x.Key.Split(',')[0], @"^https?://|:443$", "")); var ex = Dig(js, "extensions", "settings") as Dictionary<string, object>; if (ex != null) foreach (var x in ex) { string lo = Convert.ToString(Dig(x.Value, "location")); if (lo == "4" || lo == "8") add(Sev.Warn, nm + ": extensão carregada de uma pasta", Convert.ToString(Dig(x.Value, "path")) + ". Fora da loja oficial. Normal para quem programa; se não for o caso, remova nas extensões do navegador.", null); } } catch (OperationCanceledException) { throw; } catch { }
                    if (sites.Count > 0) add(sites.Count > 15 ? Sev.Warn : Sev.Info, nm + ": " + (sites.Count == 1 ? "1 site pode" : sites.Count + " sites podem") + " mandar avisos", string.Join(", ", sites.Take(8)) + (sites.Count > 8 ? "…" : "") + ". Propagandas no canto da tela vêm daqui. Revise em Configurações > Notificações do navegador.", null);
                }
            Maintenance.Progress(75); log("Conferindo programas indesejados"); foreach (var b in new[] { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" }) using (var k = RegFix.Open(b)) if (k != null) foreach (var n in k.GetSubKeyNames()) using (var s = RegFix.Open(b + "\\" + n)) { string dn = s == null ? null : s.GetValue("DisplayName") as string, un = s == null ? null : s.GetValue("UninstallString") as string; if (dn != null && IsPup(dn)) add(Sev.Warn, "Programa indesejado: " + dn, "Costuma vir de brinde, mostrar propaganda ou alarmes falsos. O desinstalador dele será aberto.", un); }
            Maintenance.Progress(100); int w = l.Count(i => i.Sev >= Sev.Warn); Maintenance.Found(w, 0, w == 0 ? "Nenhum sinal de adware" : w == 1 ? "1 ponto para conferir" : w + " pontos para conferir"); return l.OrderByDescending(i => i.Sev).ToList();
        }
        static string ReadShared(string f) { using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd(); }
        static object Dig(object o, params string[] path) { foreach (var p in path) { var d = o as Dictionary<string, object>; if (d == null || !d.TryGetValue(p, out o)) return null; } return o; }
        public static void AdwareRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            var reg = sel.Where(i => i.Tag is List<RegChange>).ToList(); if (reg.Count > 0) RegFix.Fix(reg, "adware", null, log, ct);
            foreach (var i in sel) { ct.ThrowIfCancellationRequested(); try { var k = i.Tag as Link; if (k != null) { Quarantine.Put(k.File, "Atalho antes da correção", true); dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); dynamic q = sh.CreateShortcut(k.File); q.Arguments = ""; q.Save(); log("Atalho corrigido: " + k.File); } else if (i.Tag is string) { string u = (string)i.Tag, x = RegFix.Target(u); if (Regex.IsMatch(u, @"^\s*""?msiexec", RegexOptions.IgnoreCase)) x = Util.Sys("msiexec.exe"); if (x == null || !File.Exists(x)) throw new Exception("o desinstalador não foi encontrado"); int at = u.IndexOf(Path.GetFileName(x), StringComparison.OrdinalIgnoreCase); string a = at < 0 ? Regex.Replace(u, @"^\s*""?msiexec(\.exe)?""?", "", RegexOptions.IgnoreCase) : u.Substring(at + Path.GetFileName(x).Length).TrimStart('"'); Process.Start(new ProcessStartInfo(x, a.Trim()) { UseShellExecute = true }); log("Desinstalador aberto: " + i.Name); } } catch (Exception e) { log("Falhou em " + i.Name + ": " + e.Message); } }
            if (reg.Count > 0) log("Feche e abra os navegadores para as mudanças valerem.");
        }

        // ---------- segunda opinião ----------
        public class Vendor { public string Name, Detail, Url, File, Signer; }
        static readonly Vendor[] Vendors = {
            new Vendor { Name = "Malwarebytes AdwCleaner", Detail = "Adware, barras e sequestro de navegador. 10 MB. Uso pessoal ou em assistência técnica com até 10 pessoas; outras empresas precisam de licença paga", Url = "https://adwcleaner.malwarebytes.com/adwcleaner?channel=release", File = "AdwCleaner.exe", Signer = "Malwarebytes" },
            new Vendor { Name = "Kaspersky Virus Removal Tool", Detail = "Vírus, trojans e rootkits ativos. 135 MB. Confira na janela dele os termos de uso", Url = "https://devbuilds.s.kaspersky-labs.com/devbuilds/KVRT/latest/full/KVRT.exe", File = "KVRT.exe", Signer = "Kaspersky" },
            new Vendor { Name = "ESET Online Scanner", Detail = "Exame completo com o motor da ESET. 8 MB, mais as definições. Confira na janela dele os termos de uso", Url = "https://download.eset.com/com/eset/tools/online_scanner/latest/esetonlinescanner.exe", File = "ESETOnlineScanner.exe", Signer = "ESET" } };
        public static List<Item> VendorList(Action<string> log, CancellationToken ct) { return Vendors.Select((v, i) => new Item { Name = v.Name, Detail = v.Detail, Tag = v, Checked = i == 0 }).ToList(); }
        static string Tools { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetGrid", "Ferramentas"); } }
        /// <summary>Só passa um arquivo com assinatura digital válida e do próprio fabricante.</summary>
        public static void Verify(string file, string signer, CancellationToken ct) { var s = Ps("$s=Get-AuthenticodeSignature -LiteralPath '" + file.Replace("'", "''") + "'; [string]$s.Status + '|' + [string]$s.SignerCertificate.Subject", 60000, ct).Trim().Split(new[] { '|' }, 2); var o = Regex.Match(s.Length > 1 ? s[1] : "", @"(?:^|,\s*)O=(""[^""]+""|[^,]+)"); if (s[0] != "Valid" || o.Groups[1].Value.IndexOf(signer, StringComparison.OrdinalIgnoreCase) < 0) throw new Exception("o arquivo baixado não tem a assinatura digital da " + signer + " e foi descartado."); }
        public static void VendorRun(List<Item> sel, Action<string> log, CancellationToken ct)
        {
            RegFix.Secure(Tools); foreach (var i in sel)
            {
                var v = (Vendor)i.Tag; string f = Path.Combine(Tools, v.File), t = f + ".parte.exe"; log("Baixando " + v.Name + " do site do fabricante"); try { File.Delete(t); Get(v.Url, t, ct); log("Conferindo a assinatura digital"); Verify(t, v.Signer, ct); if (File.Exists(f)) File.Delete(f); File.Move(t, f); } catch { try { File.Delete(t); } catch { } throw; }
                Process.Start(new ProcessStartInfo(f) { UseShellExecute = true, WorkingDirectory = Tools }); log(v.Name + " aberto. Leia e aceite os termos na janela dele, e faça o exame por lá.");
            }
        }
        static void Get(string url, string file, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; var q = (HttpWebRequest)WebRequest.Create(url); q.UserAgent = "NetGrid"; q.Timeout = 30000; q.ReadWriteTimeout = 60000; using (var r = (HttpWebResponse)q.GetResponse()) { if (r.ResponseUri.Scheme != "https") throw new Exception("o site respondeu sem conexão segura."); using (var s = r.GetResponseStream()) using (var o = new FileStream(file, FileMode.CreateNew)) { var b = new byte[1 << 16]; long n = 0, all = r.ContentLength; int k; while ((k = s.Read(b, 0, b.Length)) > 0) { ct.ThrowIfCancellationRequested(); o.Write(b, 0, k); n += k; if (n > 600L << 20) throw new Exception("o arquivo é grande demais."); if (all > 0) Maintenance.Progress(95.0 * n / all); } if (all > 0 && n != all) throw new Exception("o download veio incompleto."); } }
        }
    }
}
