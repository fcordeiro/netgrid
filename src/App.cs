using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;

[assembly: AssemblyTitle("NetGrid")]
[assembly: AssemblyDescription("Diagnóstico de rede portátil")]
[assembly: AssemblyCompany("Fernando J. Cordeiro")]
[assembly: AssemblyCopyright("© 2026 Fernando J. Cordeiro. Licença PolyForm Noncommercial 1.0.0")]
[assembly: AssemblyProduct("NetGrid")]
[assembly: AssemblyVersion(NetGrid.App.Version)]
[assembly: AssemblyFileVersion(NetGrid.App.Version)]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace NetGrid
{
    public static class App
    {
        public const string Version = "1.4.0", Site = "https://fernandojcordeiro.com.br/software/netgrid", RepoUrl = "https://github.com/" + Updater.Repo;
        static JavaScriptSerializer Js { get { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; } }
        public static void SaveJson(object o, string path) { File.WriteAllText(path, Js.Serialize(o)); }
        public static Report LoadReport(string path) { return Js.Deserialize<Report>(File.ReadAllText(path)); }

        /*  NetGrid.exe                          abre a interface
            --scan saida.json                    diagnóstico completo sem interface
            --analyze captura saida.json ip      analisa uma captura existente
            --open captura saida.html [ip]       relatório de uma captura feita em outro computador
            --list-tools saida.txt               lista o que a manutenção encontraria, sem alterar nada
            --map saida.txt [letra]              resume o mapa do disco (administrador)
            --shots pasta [relatorio.json]       salva imagens das telas
            --pdf relatorio.json saida.pdf [completo]   gera o PDF de um relatório salvo
            --tools pasta ["Nome;!Nome"]         fotografa as ferramentas de manutenção; só executa as marcadas com !
            --festa pasta                        fotografa o resumo da limpeza, com números fictícios
            --auto pasta                         roda o diagnóstico na interface e salva tudo   */
        [STAThread]
        public static int Main(string[] a)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; ServicePointManager.DefaultConnectionLimit = 64; ServicePointManager.Expect100Continue = false;
            Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo("pt-BR");
            try
            {
                if (a.Length >= 2 && a[0] == "--scan")
                {
                    string dst = Path.GetFullPath(a[1]); var log = new List<string>(); var e = new ScanEngine(); e.OnStage = (i, s, m) => { if (s != StageState.Running) lock (log) log.Add(ScanEngine.Stages[i] + " [" + s + "] " + m); };
                    var r = e.Run(null, null, CancellationToken.None); SaveJson(r, dst); ReportHtml.Save(r, Path.ChangeExtension(dst, ".html")); File.WriteAllLines(Path.ChangeExtension(dst, ".log"), log); return 0;
                }
                if (a.Length >= 4 && a[0] == "--analyze")
                {
                    string src = Path.GetFullPath(a[1]), dst = Path.GetFullPath(a[2]), tmp = Path.Combine(Util.Session, "n.pcap"); var c = new CaptureStats(); var n = PcapNormalizer.Run(src, tmp); c.Converted = n.Converted; c.Duplicates = n.Duplicates; c.Undecoded = n.Undecoded;
                    Tshark.Analyze(tmp, c, new Tshark.Context { Local = new HashSet<string>(a[3].Split(',')), Gateway = a.Length > 4 ? a[4] : null }, CancellationToken.None); SaveJson(c, dst); return 0;
                }
                if (a.Length >= 3 && a[0] == "--open")
                {
                    var o = Foreign.Open(Path.GetFullPath(a[1]), CancellationToken.None); var r = Foreign.Analyze(o, a.Length > 3 ? a[3] : null, CancellationToken.None); string dst = Path.GetFullPath(a[2]); SaveJson(r, Path.ChangeExtension(dst, ".json")); ReportHtml.Save(r, dst); ReportPdf.Save(r, Path.ChangeExtension(dst, ".pdf"), true); return 0;
                }
                if (a.Length >= 3 && a[0] == "--pdf")
                {
                    var r = LoadReport(Path.GetFullPath(a[1])); Diagnosis.Build(r); r.Findings.Sort((x, y) => y.Severity.CompareTo(x.Severity)); ReportPdf.Save(r, Path.GetFullPath(a[2]), a.Length > 3 && a[3] == "completo"); return 0;
                }
                if (a.Length >= 2 && a[0] == "--map")
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew(); var m = DiskMap.Read(a.Length > 2 ? a[2] : "C", CancellationToken.None); File.WriteAllText(Path.GetFullPath(a[1]), m.Summary + " " + sw.ElapsedMilliseconds + " ms"); return 0;
                }
                if (a.Length >= 2 && a[0] == "--list-tools")
                {
                    var o = new List<string>(); foreach (var t in Maintenance.Tools()) { o.Add("== " + t.Name + (t.Status != null ? " | " + t.Status() : "")); if (t.List == null) continue; try { foreach (var i in t.List(x => { }, CancellationToken.None)) o.Add("  " + (i.Checked ? "[x] " : "[ ] ") + i.Name + " {" + i.Key + "} " + i.Detail); } catch (Exception e) { o.Add("  erro: " + e.Message); } }
                    File.WriteAllLines(Path.GetFullPath(a[1]), o); return 0;
                }
                // Pede administrador logo ao abrir. Não fica no manifesto por dois motivos: quem recusa ainda usa o modo limitado,
                // e a versão 1.0.0 não conseguiria reabrir, ao se atualizar, um programa que exige elevação.
                // "--elevado" marca que o pedido já foi feito, para nunca repetir em computadores com o UAC desligado.
                bool asked = a.Contains("--elevado"); a = a.Where(x => x != "--elevado").ToArray();
                if (!asked && (a.Length == 0 || a[0] == "--atualizado") && !Util.IsAdmin && Util.RestartAsAdmin(a)) return 0;
                if (a.Length == 0 || a[0] == "--atualizado") ThreadPool.QueueUserWorkItem(_ => Updater.RemoveOld());
                return Ui.Start(a);
            }
            catch (Exception e)
            {
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "NetGrid-erro.txt"), e.ToString()); } catch { }
                if (a.Length == 0 || a[0] == "--atualizado") MessageBox.Show("O NetGrid encontrou um erro e precisa fechar.\n\n" + e.Message, "NetGrid"); return 1;
            }
            finally { Capture.Abort(); Util.CleanupSession(); }
        }
    }
}
