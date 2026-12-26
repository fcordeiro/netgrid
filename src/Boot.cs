using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Win32;

namespace NetGrid
{
    /// <summary>Programas que abrem com o Windows: quanto cada um pesa e o interruptor que o próprio Gerenciador de Tarefas usa.</summary>
    public static class Boot
    {
        const string Ap = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        public class Prog { public string Name, Cmd, File, Path, Value, Where; public bool On = true, Store; public double Cpu, Disk, Start; public bool Measured; }
        static byte[] Bytes(string path, string value) { using (var k = RegFix.Open(path)) return k == null ? null : k.GetValue(value) as byte[]; }
        static bool Enabled(string path, string value) { var b = Bytes(path, value); return b == null || b.Length == 0 || (b[0] & 1) == 0; }

        public static List<Prog> All()
        {
            var l = new List<Prog>(); foreach (var e in Threats.Entries(CancellationToken.None, true))
            {
                if (e.Where == "Abre com o Windows") { string p = e.Undo[0].Path; if (p.EndsWith("Once") || e.Name == "" && string.IsNullOrWhiteSpace(e.Cmd)) continue; string a = p.Substring(0, 4) + Ap + (p.Contains("WOW6432Node") ? "Run32" : "Run"); l.Add(new Prog { Name = e.Name, Cmd = e.Cmd, File = e.File, Path = a, Value = e.Name, Where = e.Where, On = Enabled(a, e.Name) }); }
                else if (e.Where == "Pasta Inicializar") { string a = (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), e.Name)) ? "HKCU" : "HKLM") + Ap + "StartupFolder"; l.Add(new Prog { Name = Path.GetFileNameWithoutExtension(e.Name), Cmd = e.Cmd, File = e.File, Path = a, Value = e.Name, Where = e.Where, On = Enabled(a, e.Name) }); }
            }
            string sb = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData"; using (var k = RegFix.Open(sb)) if (k != null) foreach (var pk in k.GetSubKeyNames()) using (var q = RegFix.Open(sb + "\\" + pk)) if (q != null) foreach (var t in q.GetSubKeyNames()) using (var s = RegFix.Open(sb + "\\" + pk + "\\" + t)) { object st = s == null ? null : s.GetValue("State"); if (st is int && s.GetValue("UserEnabledStartupOnce") != null) l.Add(new Prog { Name = Regex.Replace(pk.Split('_')[0], @"^.*\.", "") + (t.Length < 24 ? " (" + t + ")" : ""), Cmd = pk, Path = sb + "\\" + pk + "\\" + t, Value = "State", Where = "Aplicativo da Loja", Store = true, On = (int)st == 2 || (int)st == 4 }); }
            return l.GroupBy(p => p.Path + "|" + p.Value).Select(g => g.First()).ToList();
        }
        /// <summary>Medição que o Windows faz em cada entrada: processador e disco usados por programa.</summary>
        static void Measure(List<Prog> l)
        {
            try
            {
                string d = Util.Sys(@"wdi\LogFiles\StartupInfo"), sid = WindowsIdentity.GetCurrent().User.Value; var f = new DirectoryInfo(d).GetFiles(sid + "_StartupInfo*.xml").OrderByDescending(x => x.LastWriteTime).FirstOrDefault(); if (f == null) return; MeasuredAt = f.LastWriteTime; Fill(l, XDocument.Load(f.FullName));
            }
            catch (UnauthorizedAccessException) { } catch (IOException) { } catch (System.Xml.XmlException) { }
        }
        public static void Fill(List<Prog> l, XDocument x)
        {
            Func<XElement, string, double> num = (e, n) => { var q = e.Elements().FirstOrDefault(y => y.Name.LocalName == n); double v; return q != null && double.TryParse(q.Value.Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0; };
            foreach (var g in x.Descendants().Where(e => e.Name.LocalName == "Process" && e.Attribute("Name") != null).GroupBy(e => Path.GetFileName(e.Attribute("Name").Value), StringComparer.OrdinalIgnoreCase)) foreach (var p in l.Where(q => q.File != null && Path.GetFileName(q.File).Equals(g.Key, StringComparison.OrdinalIgnoreCase))) { p.Measured = true; p.Cpu = g.Sum(e => num(e, "CpuUsage")) / 1e6; p.Disk = g.Sum(e => num(e, "DiskUsage")); }
        }
        static DateTime? MeasuredAt; public static volatile List<Bar> Bars = new List<Bar>();
        // Mesmos limites que o Gerenciador de Tarefas usa para alto, médio e baixo.
        static int Weight(Prog p) { return !p.Measured ? 0 : p.Cpu > 1 || p.Disk > 3e6 ? 3 : p.Cpu > .3 || p.Disk > 3e5 ? 2 : 1; }

        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            var l = All(); Measure(l); var r = new List<Item>(); var b = Ev.Read("Microsoft-Windows-Diagnostics-Performance/Operational", "(EventID=100)", 60, 5); string[] w = { "ainda não medido", "leve", "médio", "pesado" };
            if (b.Count > 0) { double t, post; double.TryParse(b[0]["BootTime"], out t); double.TryParse(b[0]["BootPostBootTime"], out post); r.Add(new Item { Name = "Última inicialização medida: " + (t / 1000).ToString("0") + " s", Detail = "Em " + b[0].When.ToString("dd/MM 'às' HH:mm") + ". Desse total, " + (post / 1000).ToString("0") + " s foram depois de aparecer a área de trabalho, quando os programas abaixo carregam.", Sev = t > 90000 ? Sev.Warn : Sev.Ok, Locked = true }); }
            foreach (var e in Ev.Read("Microsoft-Windows-Diagnostics-Performance/Operational", "(EventID=101 or EventID=102 or EventID=103 or EventID=109)", 30, 60).GroupBy(e => e["FriendlyName"] == "" ? e["Name"] : e["FriendlyName"]).Where(g => g.Key != "").Take(4)) { double t = e.Max(x => { double v; return double.TryParse(x["TotalTime"], out v) ? v : 0; }); if (t > 1000) r.Add(new Item { Name = e.Key + " atrasou a inicialização", Detail = (e.First().Id == 102 ? "Driver" : e.First().Id == 103 ? "Serviço" : e.First().Id == 109 ? "Dispositivo" : "Programa") + " que levou até " + (t / 1000).ToString("0.0") + " s para carregar, segundo o registro do Windows.", Sev = Sev.Warn, Locked = true }); }
            Bars = l.Where(p => p.Measured && p.On).OrderByDescending(p => p.Cpu + p.Disk / 2e7).Take(8).Select(p => new Bar { Name = p.Name, Value = p.Cpu + p.Disk / 2e7, Text = p.Cpu.ToString("0.0") + " s de processador", Sub = Util.Bytes(p.Disk) + " de disco", Sev = Weight(p) == 3 ? Sev.Warn : Sev.Ok }).ToList();
            foreach (var p in l.OrderByDescending(p => p.On).ThenByDescending(Weight).ThenByDescending(p => p.Cpu)) r.Add(new Item { Name = (p.On ? "" : "Desligado: ") + p.Name, Detail = (p.On ? "Peso na inicialização: " + w[Weight(p)] + (p.Measured ? " (" + p.Cpu.ToString("0.0") + " s de processador, " + Util.Bytes(p.Disk) + " de disco)" : "") : "Marque para voltar a abrir com o Windows") + " · " + (p.Store ? p.Where : p.File ?? p.Cmd), Tag = p, Sev = Sev.Ok });
            if (l.Count == 0) r.Add(new Item { Name = "Nenhum programa abre junto com o Windows", Locked = true }); if (MeasuredAt == null || b.Count == 0) r.Add(new Item { Name = "Sobre a medição", Detail = MeasuredAt == null ? "O Windows ainda não gravou o peso dos programas nesta conta. Ele mede quando você entra, depois de reiniciar." : "Peso medido na entrada de " + MeasuredAt.Value.ToString("dd/MM 'às' HH:mm") + ". O tempo total não foi registrado pelo Windows neste computador.", Locked = true }); return r;
        }
        public static void Set(Prog p, bool on)
        {
            using (var k = Reg(p.Path)) { if (k == null) throw new UnauthorizedAccessException("sem permissão"); if (p.Store) { k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord); return; } var b = new byte[12]; b[0] = (byte)(on ? 2 : 3); if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4); k.SetValue(p.Value, b, RegistryValueKind.Binary); } p.On = on;
        }
        static RegistryKey Reg(string path) { var r = RegistryKey.OpenBaseKey(path.StartsWith("HKLM") ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64); return r.CreateSubKey(path.Substring(5)); }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { foreach (var i in sel) { var p = (Prog)i.Tag; try { Set(p, !p.On); log((p.On ? "Voltou a abrir com o Windows: " : "Não abre mais com o Windows: ") + p.Name); } catch (Exception e) { log("Não foi possível mudar " + p.Name + ": " + e.Message); } } log("Vale a partir da próxima vez que você entrar no Windows."); }
        /// <summary>O mesmo interruptor, como passo com caminho de volta.</summary>
        public static Step Off(string area, string name, Prog p) { var b = Bytes(p.Path, p.Value); string h = "\" /t REG_BINARY /d ", v = "add \"" + p.Path + "\" /v \"" + p.Value; return new Step { Area = area, Name = name, Exe = "reg.exe", Args = v + h + "030000000000000000000000 /f /reg:64", BackExe = "reg.exe", BackArgs = b == null ? "delete \"" + p.Path + "\" /v \"" + p.Value + "\" /f /reg:64" : v + h + BitConverter.ToString(b).Replace("-", "") + " /f /reg:64" }; }
    }
}
