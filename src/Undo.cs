using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace NetGrid
{
    /// <summary>Uma mudança com o caminho de volta: o comando que aplica e o que desfaz.</summary>
    public class Step { public string Area, Name, Exe, Args, BackExe, BackArgs; }

    /// <summary>Diário das mudanças reversíveis. Cada ferramenta mostra as suas e permite voltar atrás, mesmo dias depois.</summary>
    public static class Undo
    {
        static string Saved { get { return Path.Combine(RegFix.Folder, "desfazer.json"); } }
        // O arquivo guarda comandos que serão executados como administrador: só vale se pertencer aos administradores.
        static List<Step> Load() { try { return File.Exists(Saved) && RegFix.Trusted(Saved) ? new JavaScriptSerializer().Deserialize<List<Step>>(File.ReadAllText(Saved)) ?? new List<Step>() : new List<Step>(); } catch { return new List<Step>(); } }
        static void Save(List<Step> l) { RegFix.Secure(RegFix.Folder); string t = Saved + ".novo"; File.WriteAllText(t, new JavaScriptSerializer().Serialize(l)); if (File.Exists(Saved)) File.Delete(Saved); File.Move(t, Saved); }
        static void Exec(string exe, string args) { var r = Util.Run(Util.Sys(exe), args, 300000); if (r.Code != 0 && r.Code != 3010) throw new Exception((r.Err + " " + r.Out).Trim().Split('\n')[0].Trim()); }

        /// <summary>Grava primeiro o caminho de volta e só então aplica.</summary>
        public static void Do(IEnumerable<Step> steps)
        {
            foreach (var s in steps) { var l = Load(); bool had = l.Any(x => x.Area == s.Area && x.BackArgs == s.BackArgs); if (!had) { l.Add(s); Save(l); } try { Exec(s.Exe, s.Args); } catch { if (!had) { l = Load(); l.RemoveAll(x => x.Area == s.Area && x.BackArgs == s.BackArgs); Save(l); } throw; } }
        }
        public static List<Item> Items(string area) { return Load().Where(s => s.Area == area).GroupBy(s => s.Name).Select(g => new Item { Key = "undo", Name = "Desfazer: " + g.Key, Detail = "Mudança feita pelo NetGrid neste computador", Tag = g.Key }).ToList(); }
        public static void Back(string area, string name) { foreach (var s in Load().Where(x => x.Area == area && x.Name == name).Reverse().ToList()) { try { Exec(s.BackExe, s.BackArgs); } catch { if (!s.BackArgs.StartsWith("delete ")) throw; /* o valor já não existe: nada a remover */ } var l = Load(); l.RemoveAll(x => x.Area == area && x.BackArgs == s.BackArgs); Save(l); } }


        /// <summary>Grava um número no registro, com a volta ao valor que estava lá.</summary>
        public static Step Dword(string area, string name, string path, string value, int num)
        {
            string back; using (var k = RegFix.Open(path)) { object o = k == null ? null : k.GetValue(value); back = o == null ? "delete \"" + path + "\" /v \"" + value + "\" /f /reg:64" : o is int ? "add \"" + path + "\" /v \"" + value + "\" /t REG_DWORD /d " + (uint)(int)o + " /f /reg:64" : "add \"" + path + "\" /v \"" + value + "\" /t REG_SZ /d \"" + o + "\" /f /reg:64"; }
            return new Step { Area = area, Name = name, Exe = "reg.exe", Args = "add \"" + path + "\" /v \"" + value + "\" /t REG_DWORD /d " + num + " /f /reg:64", BackExe = "reg.exe", BackArgs = back };
        }
        public static int Int(string path, string value, int none = -1) { using (var k = RegFix.Open(path)) { object o = k == null ? null : k.GetValue(value); int n; return o == null ? none : o is int ? (int)o : int.TryParse(o.ToString(), out n) ? n : none; } }
        public static string Text(string path, string value) { using (var k = RegFix.Open(path)) return k == null ? "" : Convert.ToString(k.GetValue(value)); }

        /// <summary>Executa a lista marcada: itens "undo" voltam atrás, os demais seguem para a ação da ferramenta.</summary>
        public static void Run(string area, List<Item> sel, Action<string> log, System.Threading.CancellationToken ct, Func<Item, IEnumerable<Step>> make)
        {
            int n = 0; foreach (var i in sel) { ct.ThrowIfCancellationRequested(); try { if (i.Key == "undo") { Back(area, (string)i.Tag); log("Desfeito: " + i.Tag); } else { Do(make(i)); log("Feito: " + i.Name); } } catch (OperationCanceledException) { throw; } catch (Exception e) { log("Não foi possível: " + i.Name + ". " + e.Message); } Maintenance.Progress(100.0 * ++n / sel.Count); }
        }
    }

    /// <summary>Leitura dos registros de eventos do Windows, com os campos pelo nome (não dependem do idioma).</summary>
    public class Ev
    {
        public DateTime When; public int Id; public string From; public Dictionary<string, string> F = new Dictionary<string, string>(); public string this[string k] { get { string v; return F.TryGetValue(k, out v) ? v : ""; } }
        public static List<Ev> Read(string log, string where, int days, int max, string data = null)
        {
            var l = new List<Ev>(); try
            {
                string time = "TimeCreated[timediff(@SystemTime) <= " + days * 86400000L + "]"; var q = new System.Diagnostics.Eventing.Reader.EventLogQuery(log, System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[" + where + " and " + time + "]" + (data == null ? "" : " and EventData[Data='" + data + "']") + "]") { ReverseDirection = true };
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q)) for (var e = r.ReadEvent(TimeSpan.FromSeconds(10)); e != null && l.Count < max; e = r.ReadEvent(TimeSpan.FromSeconds(10))) using (e)
                    { var x = System.Xml.Linq.XElement.Parse(e.ToXml()); var o = new Ev { When = e.TimeCreated ?? DateTime.Now, Id = e.Id, From = e.ProviderName }; int n = 0; foreach (var d in x.Descendants().Where(y => y.Name.LocalName == "Data" || y.Parent != null && y.Parent.Parent != null && y.Parent.Parent.Name.LocalName == "UserData")) { var a = d.Attribute("Name"); o.F[a != null ? a.Value : d.Name.LocalName == "Data" ? n.ToString() : d.Name.LocalName] = d.Value; n++; } l.Add(o); }
            }
            catch (System.Diagnostics.Eventing.Reader.EventLogException) { } catch (UnauthorizedAccessException) { } return l;
        }
        public static string By(string provider, params int[] ids) { return "Provider[@Name='" + provider + "']" + (ids.Length == 0 ? "" : " and (" + string.Join(" or ", ids.Select(i => "EventID=" + i)) + ")"); }
    }
}
