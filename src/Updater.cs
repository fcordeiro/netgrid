using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace NetGrid
{
    public class UpdateInfo { public string Version, Url, Sha256, Notes; public long Size; }

    /// <summary>Atualização pelas versões publicadas no GitHub: procura no máximo uma vez por semana e só instala com um clique.</summary>
    public static class Updater
    {
        public const string Repo = "fcordeiro/netgrid", Asset = "NetGrid-atualizacao.zip";
        static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }
        static string OldExe { get { return Path.Combine(Util.BaseDir, "NetGrid.anterior.exe"); } }

        static string StateFile(bool write)
        {
            string near = Path.Combine(Util.BaseDir, "netgrid.config.json"), far = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetGrid", "netgrid.config.json");
            if (!write) return File.Exists(near) ? near : far;
            try { using (File.Open(near, FileMode.OpenOrCreate, FileAccess.Write)) { } return near; } catch { Directory.CreateDirectory(Path.GetDirectoryName(far)); return far; }
        }
        public static DateTime? LastCheck
        {
            get { try { return DateTime.Parse((string)new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(StateFile(false)))["ultimaBusca"], null, System.Globalization.DateTimeStyles.RoundtripKind); } catch { return null; } }
            private set { try { File.WriteAllText(StateFile(true), new JavaScriptSerializer().Serialize(new { ultimaBusca = value.Value.ToString("o") })); } catch { } }
        }
        /// <summary>Data no futuro (relógio errado do cliente) também conta como vencida.</summary>
        public static bool Due { get { var l = LastCheck; return l == null || DateTime.UtcNow - l.Value >= TimeSpan.FromDays(7) || l.Value > DateTime.UtcNow.AddHours(1); } }

        static HttpWebRequest Req(string url) { var r = (HttpWebRequest)WebRequest.Create(url); r.UserAgent = "NetGrid"; r.Timeout = r.ReadWriteTimeout = 15000; return r; }

        /// <returns>null quando esta já é a versão mais nova.</returns>
        public static UpdateInfo Check()
        {
            string json; var rq = Req("https://api.github.com/repos/" + Repo + "/releases/latest"); rq.Accept = "application/vnd.github+json";
            try { using (var rs = rq.GetResponse()) using (var sr = new StreamReader(rs.GetResponseStream())) json = sr.ReadToEnd(); }
            catch (WebException e) { var h = e.Response as HttpWebResponse; if (h != null && h.StatusCode == HttpStatusCode.NotFound) { LastCheck = DateTime.UtcNow; return null; } throw; }
            var d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json); LastCheck = DateTime.UtcNow;
            string v = ((string)d["tag_name"]).TrimStart('v'); if (new Version(v) <= new Version(App.Version)) return null;
            foreach (Dictionary<string, object> a in (IEnumerable)d["assets"])
            {
                if ((string)a["name"] != Asset) continue; object dg; a.TryGetValue("digest", out dg); string s = dg as string;
                if (s == null || !s.StartsWith("sha256:")) throw new Exception("a versão publicada não informa o código de verificação");
                return new UpdateInfo { Version = v, Url = (string)a["browser_download_url"], Sha256 = s.Substring(7), Size = Convert.ToInt64(a["size"]), Notes = d["body"] as string };
            }
            throw new Exception("a versão " + v + " não traz o arquivo de atualização");
        }

        public static void Install(UpdateInfo u, Action<int> progress)
        {
            if (!u.Url.StartsWith("https://github.com/" + Repo + "/", StringComparison.OrdinalIgnoreCase)) throw new Exception("endereço de download inesperado");
            string dir = Path.Combine(Util.Session, "atualizacao"), zip = dir + ".zip"; if (Directory.Exists(dir)) Directory.Delete(dir, true);
            using (var rs = Req(u.Url).GetResponse()) using (var i = rs.GetResponseStream()) using (var o = File.Create(zip)) { var b = new byte[81920]; int n; long t = 0; while ((n = i.Read(b, 0, b.Length)) > 0) { o.Write(b, 0, n); t += n; if (u.Size > 0) progress((int)(100 * t / u.Size)); } }
            using (var f = File.OpenRead(zip)) using (var h = SHA256.Create()) if (!string.Equals(BitConverter.ToString(h.ComputeHash(f)).Replace("-", ""), u.Sha256, StringComparison.OrdinalIgnoreCase)) throw new Exception("o arquivo baixado não confere com o publicado; nada foi alterado");
            ZipFile.ExtractToDirectory(zip, dir); string novo = Path.Combine(dir, "NetGrid.exe");
            if (!File.Exists(novo) || new Version(FileVersionInfo.GetVersionInfo(novo).FileVersion) < new Version(u.Version)) throw new Exception("o pacote de atualização está incompleto; nada foi alterado");

            // O Windows deixa renomear um .exe em uso; se a cópia falhar, o original volta ao lugar.
            string exe = Exe; if (File.Exists(OldExe)) File.Delete(OldExe); File.Move(exe, OldExe);
            try { File.Copy(novo, exe); } catch { if (File.Exists(exe)) File.Delete(exe); File.Move(OldExe, exe); throw; }
            foreach (var f in Directory.GetFiles(dir)) { string name = Path.GetFileName(f), dst = Path.Combine(Util.BaseDir, name); if (name == "NetGrid.exe" || (name == "jogos.json" && GamesEdited(dst))) continue; try { File.Copy(f, dst, true); } catch { } }
        }
        static bool GamesEdited(string path) { if (!File.Exists(path)) return false; using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("jogos.json"))) return File.ReadAllText(path) != r.ReadToEnd(); }
        public static void Restart() { Process.Start(new ProcessStartInfo(Exe.Equals(OldExe, StringComparison.OrdinalIgnoreCase) ? Path.Combine(Util.BaseDir, "NetGrid.exe") : Exe, "--atualizado") { UseShellExecute = false, WorkingDirectory = Util.BaseDir }); }
        public static void RemoveOld() { for (int i = 0; i < 20 && File.Exists(OldExe); i++) try { File.Delete(OldExe); } catch { System.Threading.Thread.Sleep(500); } }
    }
}
