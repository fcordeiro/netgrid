using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace NetGrid
{
    /// <summary>Desgaste, temperatura e erros que o próprio disco relata (SMART e registro de saúde NVMe).</summary>
    public static class DiskHealth
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string f, uint acc, int share, IntPtr sec, int disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint code, byte[] a, int an, byte[] b, int bn, out int got, IntPtr o);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        public class Info { public string Name, Kind; public double Left = -1, Temp = -1, Hours = -1, Written = -1; public long Bad = -1, Pending = -1, Media = -1, Unsafe = -1; public bool Failing, Read; public string Warn = ""; public int Health; } // Left = % de vida útil restante
        static byte[] Nvme(int disk)
        {
            var h = CreateFileW(@"\\.\PhysicalDrive" + disk, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return null; try { foreach (int prop in new[] { 50, 49 }) { var q = new byte[8 + 40 + 512]; int[] v = { prop, 0, 3, 2, 2, 0, 40, 512 }; for (int i = 0; i < v.Length; i++) BitConverter.GetBytes(v[i]).CopyTo(q, i * 4); var r = new byte[q.Length]; int n; if (DeviceIoControl(h, 0x2D1400, q, q.Length, r, r.Length, out n, IntPtr.Zero) && n >= 48 + 192) { var d = new byte[512]; Array.Copy(r, 48, d, 0, Math.Min(512, n - 48)); if (d.Any(x => x != 0)) return d; } } return null; } finally { CloseHandle(h); }
        }
        static double Big(byte[] d, int o) { return BitConverter.ToUInt64(d, o) + BitConverter.ToUInt64(d, o + 8) * 18446744073709551616.0; }
        public static void FromNvme(Info i, byte[] d)
        {
            i.Read = true; i.Temp = BitConverter.ToUInt16(d, 1) - 273; i.Left = Math.Max(0, 100 - d[5]); i.Written = Big(d, 48) * 512000; i.Hours = Big(d, 128); i.Unsafe = (long)Math.Min(1e15, Big(d, 144)); i.Media = (long)Math.Min(1e15, Big(d, 160)); int w = d[0];
            var s = new List<string>(); if ((w & 1) != 0 || d[3] < d[4]) s.Add("a reserva de blocos está acabando"); if ((w & 2) != 0) s.Add("temperatura fora do limite"); if ((w & 4) != 0) s.Add("confiabilidade reduzida por erros"); if ((w & 8) != 0) s.Add("entrou em modo só de leitura"); if ((w & 16) != 0) s.Add("a memória auxiliar falhou"); i.Warn = string.Join(", ", s); i.Failing = (w & 13) != 0;
        }
        public static void FromSmart(Info i, byte[] v)
        {
            i.Read = true; for (int o = 2; o + 12 <= v.Length && o < 362; o += 12) { int id = v[o]; long raw = BitConverter.ToUInt32(v, o + 5); int val = v[o + 3]; if (id == 5) i.Bad = raw; else if (id == 197) i.Pending = raw; else if (id == 198) i.Media = raw; else if (id == 9) i.Hours = raw & 0xFFFFFF; else if (id == 194 || id == 190 && i.Temp < 0) i.Temp = v[o + 5]; else if ((id == 231 || id == 233 || id == 177 || id == 202 || id == 169) && i.Kind != "HD mecânico" && val > 0 && val <= 100) i.Left = i.Left < 0 ? val : Math.Min(i.Left, val); }
        }
        public static List<Info> Read()
        {
            var l = new List<Info>(); var ata = Util.Wmi("SELECT InstanceName,VendorSpecific FROM MSStorageDriver_ATAPISmartData", @"root\wmi").ToList(); var pred = Util.Wmi("SELECT InstanceName,PredictFailure FROM MSStorageDriver_FailurePredictStatus", @"root\wmi").ToList(); var drives = Util.Wmi("SELECT Index,PNPDeviceID FROM Win32_DiskDrive").GroupBy(o => o.S("Index")).ToDictionary(g => g.Key, g => g.First().S("PNPDeviceID"));
            foreach (var o in Util.Wmi("SELECT * FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
            {
                int bus = (int)o.D("BusType"), mt = (int)o.D("MediaType"), n; string id = o.S("DeviceId"); if (!int.TryParse(id, out n) || bus == 14 || bus == 15) continue; var i = new Info { Name = o.S("FriendlyName"), Kind = mt == 4 || bus == 17 ? "SSD" : mt == 3 ? "HD mecânico" : bus == 7 ? "Disco USB" : "Disco", Health = (int)o.D("HealthStatus") }; if (bus == 17) { var d = Nvme(n); if (d != null) FromNvme(i, d); }
                string pnp; if (!i.Read && drives.TryGetValue(id, out pnp)) { var a = ata.FirstOrDefault(x => x.S("InstanceName").StartsWith(pnp, StringComparison.OrdinalIgnoreCase)); if (a != null) FromSmart(i, (byte[])a["VendorSpecific"]); var p = pred.FirstOrDefault(x => x.S("InstanceName").StartsWith(pnp, StringComparison.OrdinalIgnoreCase)); if (p != null && p.S("PredictFailure") == "True") i.Failing = true; }
                try { foreach (ManagementObject c in o.GetRelated("MSFT_StorageReliabilityCounter")) { if (i.Temp <= 0 && c.D("Temperature") > 0) i.Temp = c.D("Temperature"); if (i.Hours < 0 && c["PowerOnHours"] != null) i.Hours = c.D("PowerOnHours"); if (i.Left < 0 && c["Wear"] != null && i.Kind == "SSD") i.Left = Math.Max(0, 100 - c.D("Wear")); if (i.Media < 0 && c["ReadErrorsUncorrected"] != null) i.Media = (long)c.D("ReadErrorsUncorrected"); i.Read = true; } } catch (ManagementException) { } l.Add(i);
            } return l;
        }
        public static Item Judge(Info i)
        {
            var bad = new List<string>(); var s = Sev.Ok; Action<Sev, string> add = (v, t) => { bad.Add(t); if (v > s) s = v; }; if (i.Failing || i.Health == 2) add(Sev.Crit, i.Warn != "" ? i.Warn : "o próprio disco prevê que vai falhar"); else if (i.Warn != "") add(Sev.Warn, i.Warn); else if (i.Health == 1) add(Sev.Warn, "o Windows o marcou em alerta"); if (i.Pending > 0) add(Sev.Crit, i.Pending + " setores não puderam ser lidos"); if (i.Bad > 0) add(i.Bad >= 50 ? Sev.Crit : Sev.Warn, i.Bad + (i.Bad == 1 ? " setor trocado por defeito" : " setores trocados por defeito")); if (i.Media > 0) add(i.Media >= 10 ? Sev.Crit : Sev.Warn, i.Media + (i.Media == 1 ? " erro de leitura sem correção" : " erros de leitura sem correção")); if (i.Left >= 0 && i.Left <= 10) add(i.Left <= 2 ? Sev.Crit : Sev.Warn, "vida útil quase no fim"); if (i.Temp >= (i.Kind == "SSD" ? 72 : 55)) add(Sev.Warn, "temperatura alta");
            var f = new List<string>(); if (i.Left >= 0) f.Add("vida útil restante " + i.Left.ToString("0") + "%"); if (i.Temp > 0) f.Add(i.Temp.ToString("0") + " °C"); if (i.Hours >= 0) f.Add("ligado por " + (i.Hours >= 48 ? (i.Hours / 24).ToString("N0") + " dias" : i.Hours.ToString("0") + " h")); if (i.Written > 0) f.Add(Util.Bytes(i.Written) + " gravados"); if (i.Unsafe > 0) f.Add(i.Unsafe + " desligamentos sem aviso"); string facts = f.Count == 0 ? (i.Read ? "Sem detalhes informados." : "Este disco não informa a saúde (comum em gavetas USB e RAID).") : char.ToUpper(string.Join(" · ", f)[0]) + string.Join(" · ", f).Substring(1) + ".";
            return new Item { Name = i.Name + (s == Sev.Crit ? ": risco de perder arquivos" : s == Sev.Warn ? ": atenção" : i.Read ? ": saudável" : ": sem leitura"), Detail = (bad.Count > 0 ? "Motivo: " + string.Join(", ", bad) + ". " + (s == Sev.Crit ? "Copie os arquivos importantes agora e planeje a troca. " : "Mantenha um backup em dia. ") : "") + facts, Sev = s, Locked = true };
        }
        public static volatile List<Bar> Bars = new List<Bar>();
        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            var d = Read(); Bars = d.Select(i => { var j = Judge(i); return new Bar { Name = i.Name, Note = i.Kind, Value = i.Left >= 0 ? i.Left : j.Sev == Sev.Crit ? 10 : j.Sev == Sev.Warn ? 60 : i.Read ? 100 : 0, Text = i.Left >= 0 ? i.Left.ToString("0") + "% de vida útil" : j.Sev == Sev.Crit ? "em risco" : j.Sev == Sev.Warn ? "em alerta" : i.Read ? "sem alertas" : "não informa", Sub = i.Temp > 0 ? i.Temp.ToString("0") + " °C" : "", Sev = j.Sev }; }).ToList(); var l = d.Select(Judge).OrderByDescending(i => i.Sev).ToList(); if (l.Count == 0) l.Add(new Item { Name = "O Windows não listou nenhum disco", Locked = true }); return l;
        }
    }

    /// <summary>Quanto a bateria perdeu e o que faz o computador ligar sozinho.</summary>
    public static class Power
    {
        const string Area = "bateria"; public static volatile List<Bar> Bars = new List<Bar>();
        static string Cfg(string a) { return Util.Run(Util.Sys("powercfg.exe"), a, 20000).Out; }
        public static List<Item> List(Action<string> log, CancellationToken ct)
        {
            var l = new List<Item>(); var bars = new List<Bar>(); string f = Path.Combine(Util.Session, "bateria.xml"); try { File.Delete(f); } catch { } Cfg("/batteryreport /xml /output \"" + f + "\""); int n = 0;
            if (File.Exists(f)) foreach (var b in XDocument.Load(f).Descendants().Where(x => x.Name.LocalName == "Battery"))
            {
                Func<string, string> v = k => { var e = b.Elements().FirstOrDefault(x => x.Name.LocalName == k); return e == null ? "" : e.Value.Trim(); }; double d, c, cy; double.TryParse(v("DesignCapacity"), out d); double.TryParse(v("FullChargeCapacity"), out c); double.TryParse(v("CycleCount"), out cy); if (d <= 0) continue; double pct = Math.Min(100, 100 * c / d); n++; var s = pct < 50 ? Sev.Crit : pct < 75 ? Sev.Warn : Sev.Ok; bars.Add(new Bar { Name = n == 1 ? "Bateria" : "Bateria " + n, Note = v("Manufacturer"), Value = pct, Text = pct.ToString("0") + "% da capacidade", Sub = (c / 1000).ToString("0.0") + " de " + (d / 1000).ToString("0.0") + " Wh", Sev = s });
                l.Add(new Item { Name = pct >= 75 ? "Bateria em bom estado" : pct >= 50 ? "Bateria desgastada" : "Bateria no fim da vida", Detail = (pct >= 99.5 ? "Guarda tudo o que guardava quando nova." : "Guarda " + pct.ToString("0") + "% do que guardava quando nova.") + (cy > 0 ? " " + cy.ToString("0") + (cy == 1 ? " ciclo" : " ciclos") + " de carga." : "") + (s == Sev.Ok ? "" : " A troca devolve a autonomia original. Se ela estiver estufada, pare de usar."), Sev = s, Locked = true });
            }
            Bars = bars; Maintenance.Progress(40); ct.ThrowIfCancellationRequested(); if (n == 0) l.Add(new Item { Name = "Este computador não tem bateria", Locked = true });
            foreach (var g in Ev.Read("System", "Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and (EventID=1)", 30, 200).GroupBy(e => Why(e["WakeSourceType"], e["WakeSourceText"], e["WakeTimerOwner"])).OrderByDescending(g => g.Count()).Take(5)) { int night = g.Count(e => e.When.Hour < 6); l.Add(new Item { Name = "Voltou da suspensão " + (g.Count() == 1 ? "1 vez: " : g.Count() + " vezes: ") + g.Key, Detail = "Nos últimos 30 dias, a última em " + g.Max(e => e.When).ToString("dd/MM 'às' HH:mm") + (night > 0 ? ". " + night + " de madrugada" : "") + ".", Sev = night >= 3 ? Sev.Warn : Sev.Ok, Locked = true }); }
            string arm = Cfg("/devicequery wake_armed"); foreach (var x in arm.Split('\n').Select(q => q.Trim()).Where(q => q.Length > 3 && !Regex.IsMatch(q, @"^(NENHUM|NONE|NINGUNO)\b", RegexOptions.IgnoreCase))) l.Add(new Item { Name = "Pode acordar o computador: " + x, Detail = Regex.IsMatch(x, "keyboard|teclado", RegexOptions.IgnoreCase) ? "Se você desligar isto, o teclado deixa de acordar o computador; use o botão de energia" : "Marque para impedir. A mudança pode ser desfeita", Tag = x });
            var u = Undo.Items(Area); l.AddRange(u); Maintenance.Progress(100); return l;
        }
        static string Why(string type, string text, string owner) { return type == "1" ? "botão de energia" : !string.IsNullOrWhiteSpace(owner) ? "tarefa agendada (" + Path.GetFileName(owner) + ")" : !string.IsNullOrWhiteSpace(text) ? text : type == "0" || type == "" ? "motivo não informado pelo aparelho" : "outro motivo (" + type + ")"; }
        public static void Run(List<Item> sel, Action<string> log, CancellationToken ct) { Undo.Run(Area, sel, log, ct, i => { string d = ((string)i.Tag).Replace("\"", ""); return new[] { new Step { Area = Area, Name = d + " sem acordar o computador", Exe = "powercfg.exe", Args = "/devicedisablewake \"" + d + "\"", BackExe = "powercfg.exe", BackArgs = "/deviceenablewake \"" + d + "\"" } }; }); }
    }
}
