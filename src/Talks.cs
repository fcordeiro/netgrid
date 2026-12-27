using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NetGrid
{
    /// <summary>
    /// Conversas antigas do Claude Code cujo trabalho já está em commits. Codex, OpenCode e Antigravity ficam de fora: guardam
    /// cada conversa em bancos ou formatos próprios, e apagar por fora estragaria o histórico deles.
    /// </summary>
    public static partial class Cleaner
    {
        class Talk { public string Id, File, Title, Repo; public DateTime Last; public List<string> Meta = new List<string>(); public long Bytes; }
        /// <summary>O que o Git diz de um repositório: se está limpo e quando cada arquivo entrou num commit pela última vez.</summary>
        class RepoFacts { public bool Clean; public Dictionary<string, long> Seen; }
        /// <summary>Respostas do Git reaproveitadas durante uma busca. Na hora de apagar começa outra, do zero.</summary>
        class GitMemo { public readonly Dictionary<string, string> Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); public readonly Dictionary<string, RepoFacts> Repos = new Dictionary<string, RepoFacts>(StringComparer.OrdinalIgnoreCase); }

        static readonly HashSet<string> Editors = new HashSet<string> { "Write", "Edit", "MultiEdit", "NotebookEdit" };
        static object Get(object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        static IEnumerable<object> Each(object o) { var a = o as object[]; if (a != null) return a; var l = o as System.Collections.ArrayList; return l != null ? l.Cast<object>() : new object[0]; }

        /// <summary>Arquivos que a conversa alterou e o momento da última alteração de cada um. null = não deu para ler.</summary>
        static Dictionary<string, long> Edits(Talk t, CancellationToken ct)
        {
            var r = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 400 };
            var files = new List<string> { t.File }; files.AddRange(Walk(Path.ChangeExtension(t.File, null), ct).Where(f => f.Extension == ".jsonl").Select(f => f.FullName)); // auxiliares
            try
            {
                foreach (var f in files) using (var s = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                    for (string line; (line = s.ReadLine()) != null;)
                    {
                        ct.ThrowIfCancellationRequested(); bool tool = line.IndexOf("\"tool_use\"", StringComparison.Ordinal) >= 0 && Editors.Any(e => line.IndexOf("\"" + e + "\"", StringComparison.Ordinal) >= 0), diff = line.IndexOf("\"bashEditDiff\"", StringComparison.Ordinal) >= 0; if (!tool && !diff) continue;
                        var o = js.DeserializeObject(line); if (Get(o, "type") as string == "api-request-blob") continue; /* cópia, sem data, de edições já registradas */ var paths = new List<string>();
                        foreach (var b in Each(Get(Get(o, "message"), "content"))) if (Get(b, "type") as string == "tool_use" && Editors.Contains(Get(b, "name") as string ?? "")) paths.Add((Get(Get(b, "input"), "file_path") ?? Get(Get(b, "input"), "notebook_path")) as string);
                        foreach (var b in Each(Get(Get(Get(o, "toolUseResult"), "bashEditDiff"), "files"))) paths.Add(Get(b, "filePath") as string);
                        if (paths.Count == 0) continue; // só cita as ferramentas
                        DateTime at; if (!DateTime.TryParse(Get(o, "timestamp") as string, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out at)) return null; long when = (long)(at - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                        foreach (var p0 in paths)
                        {
                            string p = p0; if (string.IsNullOrEmpty(p)) return null; if (!Regex.IsMatch(p, @"^[A-Za-z]:[\\/]")) { string cwd = Get(o, "cwd") as string; if (cwd == null || !Regex.IsMatch(cwd, @"^[A-Za-z]:[\\/]") || p[0] == '/' || p[0] == '\\' || p[0] == '~') return null; p = Path.Combine(cwd, p); }
                            p = Path.GetFullPath(p); long old; r[p] = r.TryGetValue(p, out old) ? Math.Max(old, when) : when;
                        }
                    }
                return r;
            }
            catch (OperationCanceledException) { throw; } catch { return null; }
        }

        static string RootOf(string dir, GitMemo m, CancellationToken ct)
        {
            while (dir != null && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir); if (dir == null) return null; string v, o; if (m.Roots.TryGetValue(dir, out v)) return v;
            v = Git(dir, "rev-parse --show-toplevel", ct, out o) == 0 && o.Trim() != "" ? o.Trim().Replace('/', '\\') : null; m.Roots[dir] = v; return v;
        }
        static RepoFacts Facts(string root, GitMemo m, CancellationToken ct)
        {
            RepoFacts f; if (m.Repos.TryGetValue(root, out f)) return f; f = new RepoFacts { Seen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) }; m.Repos[root] = f; string o;
            if (Git(root, "status --porcelain=v1 --untracked-files=normal", ct, out o) != 0 || o.Trim() != "") return f; if (Git(root, "ls-files -v", ct, out o) != 0 || o.Split('\n').Any(x => x.Trim() != "" && !x.StartsWith("H "))) return f;
            // Só ramos, etiquetas e o servidor: um stash não conta como commit.
            if (Git(root, "log HEAD --branches --tags --remotes --pretty=raw --name-only --no-renames", ct, out o) != 0) return f; long at = 0;
            foreach (var x in o.Split('\n').Select(x => x.TrimEnd('\r'))) { var c = Regex.Match(x, @"^committer .* (\d+) [+-]\d{4}$"); if (c.Success) { at = long.Parse(c.Groups[1].Value); continue; } if (x == "" || x[0] == ' ') continue; long old; if (!f.Seen.TryGetValue(x, out old) || old < at) f.Seen[x] = at; }
            f.Clean = true; return f;
        }

        /// <summary>Diz por que a conversa precisa ficar. null = tudo o que ela alterou está em commits feitos depois.</summary>
        static string Unsaved(Talk t, Roots r, GitMemo m, CancellationToken ct)
        {
            if ((DateTime.Now - File.GetLastWriteTime(t.File)).TotalDays < r.IdleDays) return "uso recente"; var ed = Edits(t, ct); if (ed == null) return Unsure; bool any = false;
            foreach (var e in ed)
            {
                string p = e.Key; if (Under(p, Path.Combine(r.Local, "Temp")) || Under(p, Path.Combine(r.Profile, ".claude"))) continue; // rascunhos e memórias da própria ferramenta
                // A cópia de trabalho já foi removida: o que interessa é o repositório de onde ela saiu.
                var w = Regex.Match(p, @"^(.+?)\\\.claude\\worktrees\\[^\\]+\\(.+)$", RegexOptions.IgnoreCase); if (w.Success && !Directory.Exists(p.Substring(0, p.Length - w.Groups[2].Length))) p = w.Groups[1].Value + "\\" + w.Groups[2].Value;
                string root = RootOf(Path.GetDirectoryName(p), m, ct); if (root == null || !Under(p, root)) return "alterou arquivos fora do Git"; var f = Facts(root, m, ct); if (!f.Clean) return "alterações pendentes";
                long at; if (!f.Seen.TryGetValue(p.Substring(root.TrimEnd('\\').Length + 1).Replace('\\', '/'), out at) || at < e.Value) return "trabalho sem commit"; any = true; if (t.Repo == null) t.Repo = w.Success ? w.Groups[1].Value : root;
            }
            return any ? null : "não alterou nenhum repositório";
        }

        static bool ClaudeOpen(Roots r) { if (r.ClaudeOpen.HasValue) return r.ClaudeOpen.Value; var ps = Process.GetProcessesByName("claude"); foreach (var p in ps) p.Dispose(); return ps.Length > 0; }
        /// <summary>Tudo o que pertence a uma conversa. As memórias do projeto ficam em outra pasta e nunca entram.</summary>
        static IEnumerable<string> Parts(Talk t, Roots r) { string c = Path.Combine(r.Profile, ".claude"); yield return Path.ChangeExtension(t.File, null); foreach (var d in new[] { "file-history", "session-env", "tasks" }) yield return Path.Combine(c, d, t.Id); }

        public static Item Talks(Roots r, Action<string> log, CancellationToken ct)
        {
            string root = Path.Combine(r.Profile, @".claude\projects"), o; Guid g0; var all = new List<Talk>(); if (!Directory.Exists(root) || Leads(new DirectoryInfo(root)) || Git(null, "--version", ct, out o) != 0) return null;
            foreach (var d in new DirectoryInfo(root).GetDirectories().Where(d => !Leads(d))) try { foreach (var f in d.GetFiles("*.jsonl")) { string id = Path.GetFileNameWithoutExtension(f.Name); if (Guid.TryParseExact(id, "D", out g0)) all.Add(new Talk { Id = id, File = f.FullName, Last = f.LastWriteTime }); } } catch { }
            if (all.Count == 0) return null; var by = all.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            // O aplicativo do Claude tem uma ficha por conversa. Sem ela, a conversa apagada continuaria na lista e não abriria.
            var apps = new List<string> { Path.Combine(r.Roaming, "Claude") }; try { apps.AddRange(Directory.GetDirectories(Path.Combine(r.Local, "Claude-Data"))); } catch { } var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            foreach (var f in apps.SelectMany(a => Walk(Path.Combine(a, "claude-code-sessions"), ct)).Where(f => f.Extension == ".json"))
                try { var j = js.DeserializeObject(File.ReadAllText(f.FullName)); string id = Get(j, "cliSessionId") as string; List<Talk> ts; if (id != null && by.TryGetValue(id, out ts)) foreach (var t in ts) { t.Meta.Add(f.FullName); t.Title = Get(j, "title") as string; } }
                catch (OperationCanceledException) { throw; } catch { log("Não foi possível ler a lista de conversas do aplicativo do Claude: elas ficam como estão."); return null; }

            var memo = new GitMemo(); int held = 0; var ok = new List<Talk>(); foreach (var t in all) { if (Unsaved(t, r, memo, ct) != null) { held++; continue; } t.Bytes = new FileInfo(t.File).Length + Parts(t, r).Sum(d => Size(d, ct)); ok.Add(t); }
            if (held > 0) log(held + (held == 1 ? " conversa do Claude Code foi mantida" : " conversas do Claude Code foram mantidas") + ": uso recente, trabalho sem commit ou nada alterado em repositórios."); if (ok.Count == 0) return null;
            return Cat("Conversas antigas do Claude Code", "Paradas há mais de " + r.IdleDays + " dias, com tudo o que alteraram já em commits. Apagadas, não podem ser retomadas nem relidas. As memórias ficam", ok.GroupBy(t => t.Repo, StringComparer.OrdinalIgnoreCase).Select(g =>
            {
                var l = g.OrderByDescending(t => t.Last).ToList(); var names = l.Where(t => !string.IsNullOrWhiteSpace(t.Title)).Select(t => "“" + t.Title.Trim() + "”").Take(3).ToList(); string more = names.Count == 0 ? "" : string.Join(", ", names) + (l.Count > names.Count ? " e mais " + (l.Count - names.Count) : "") + ". ";
                var it = One(Path.GetFileName(g.Key.TrimEnd('\\')) + ": " + l.Count + (l.Count == 1 ? " conversa" : " conversas"), more + "A última é de " + l[0].Last.ToString("dd/MM/yyyy") + (l.Any(t => t.Meta.Count > 0) ? ". Feche o aplicativo do Claude antes de limpar" : ""), l.Sum(t => t.Bytes), false, (lg, c, s) => Forget(l, r, lg, c, s)); it.Personal = true; it.Key = g.Key; return it;
            }));
        }

        static long Forget(List<Talk> l, Roots r, Action<string> log, CancellationToken ct, Action<long> step)
        {
            long n = 0; int changed = 0, open = 0, kept = 0; var memo = new GitMemo();
            foreach (var t in l)
            {
                ct.ThrowIfCancellationRequested(); if (!File.Exists(t.File)) continue; if (t.Meta.Count > 0 && ClaudeOpen(r)) { open++; continue; } // aberto, o aplicativo gravaria a ficha de novo
                if (File.GetLastWriteTime(t.File) != t.Last || Unsaved(t, r, memo, ct) != null) { changed++; continue; } // pode ter mudado desde a busca
                int bad = 0; n += Remove(new FileInfo(t.File), null, CancellationToken.None, step, ref bad); if (bad > 0) { kept++; continue; }
                foreach (var p in Parts(t, r).Where(Directory.Exists)) n += Remove(new DirectoryInfo(p), null, CancellationToken.None, step, ref bad); foreach (var m in t.Meta) if (File.Exists(m)) n += Remove(new FileInfo(m), null, CancellationToken.None, step, ref bad); if (bad > 0) kept++;
            }
            if (open > 0) log("  " + open + (open == 1 ? " conversa mantida" : " conversas mantidas") + ": feche o Claude e tente de novo"); if (changed > 0) log("  " + changed + (changed == 1 ? " conversa mantida" : " conversas mantidas") + ": algo mudou desde a busca"); if (kept > 0) log("  " + kept + " com arquivos em uso ou protegidos"); return n;
        }
    }
}
