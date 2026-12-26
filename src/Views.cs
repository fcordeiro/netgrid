using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetGrid
{
    public class DonutData { public List<Slice> Slices; public string Big, Small; public DonutData(List<Slice> s, string b, string m) { Slices = s; Big = b; Small = m; } }

    /// <summary>Rosca que consulta os dados sozinha, uma vez ou a cada poucos segundos enquanto está na tela.</summary>
    public class LiveDonut : Donut, IToolView
    {
        readonly Func<DonutData> query; readonly DispatcherTimer timer; bool asking; public bool Hold;
        public LiveDonut(Func<DonutData> q, double every = 0) { query = q; if (q == null) Set(new List<Slice>(), "Pronto", ""); Loaded += (s, e) => { Reload(); if (timer != null) timer.Start(); }; if (every > 0) { timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(every) }; timer.Tick += (s, e) => { if (IsVisible) Reload(); }; Unloaded += (s, e) => timer.Stop(); } }
        public void Work(bool on) { Busy = on; InvalidateVisual(); } public void Advance(double p) { }
        public async void Reload() { if (query == null || asking || Hold) return; asking = true; try { var d = await Task.Run(query); if (d != null && !Hold) Set(d.Slices, d.Big, d.Small); } catch { } finally { asking = false; } }
    }

    /// <summary>Mapa do disco com a escolha da unidade.</summary>
    public class DiskMapPanel : StackPanel, IToolView
    {
        readonly DiskMapView map = new DiskMapView(); string letter; CancellationTokenSource ct;
        public DiskMapPanel(Func<string, Action, Button> btn)
        {
            letter = Environment.SystemDirectory.Substring(0, 1); var ds = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name.Substring(0, 1)).ToList();
            if (ds.Count > 1) { var row = new WrapPanel(); foreach (var d in ds) { string l = d; var b = btn("Disco " + l + ":", () => { letter = l; Reload(); }); b.Margin = new Thickness(0, 0, 8, 10); row.Children.Add(b); } Children.Add(row); } Children.Add(map); Loaded += (s, e) => Reload(); Unloaded += (s, e) => { if (ct != null) ct.Cancel(); };
        }
        public void Work(bool on) { map.Busy = on; map.InvalidateVisual(); } public void Advance(double p) { }
        public async void Reload() { if (ct != null) ct.Cancel(); var c = ct = new CancellationTokenSource(); string l = letter; map.Set(null, "Lendo o mapa do disco " + l + ":…"); try { var r = await Task.Run(() => DiskMap.Read(l, c.Token)); if (c == ct) map.Set(r, null); } catch (OperationCanceledException) { } catch (Exception e) { if (c == ct) map.Set(null, "O mapa não está disponível: " + e.Message); } }
    }

    public interface IHasDonut { LiveDonut Donut { get; } }

    /// <summary>Recuperação: de onde, para onde e como procurar.</summary>
    public class RecoverPanel : StackPanel, IToolView, IHasDonut
    {
        public LiveDonut Donut { get; private set; }
        static TextBlock T(string s, Brush b, double top = 0) { return new TextBlock { Text = s, FontSize = 13.5, Foreground = b, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 4) }; }
        public RecoverPanel(Func<string, Action, Button> btn)
        {
            Donut = new LiveDonut(null) { Format = v => v.ToString("N0") }; Children.Add(Donut); Margin = new Thickness(0, 0, 0, 14); var pick = new WrapPanel(); var note = T("", Pal.Amb); string sys = Environment.SystemDirectory.Substring(0, 1);
            var ds = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable).Select(d => d.Name.Substring(0, 1)).ToList(); if (Recover.Source == null || !ds.Contains(Recover.Source)) Recover.Source = ds.FirstOrDefault(d => d != sys) ?? ds.FirstOrDefault();
            Action tip = () => note.Text = Recover.Source == sys ? "Este é o disco do Windows: cada minuto de uso pode apagar de vez o que se perdeu. Em SSD, quase nada sobra." : "Não grave nada neste disco até terminar."; Children.Add(T("Onde os arquivos estavam", Pal.Mut)); foreach (var d in ds) { string l = d, n = ""; try { var i = new DriveInfo(d); n = i.IsReady ? i.VolumeLabel : "corrompido?"; } catch { } var r = new RadioButton { Content = "Disco " + d + ":" + (n == "" ? "" : " " + n), GroupName = "recsrc", IsChecked = l == Recover.Source, FontSize = 14, Height = 32, Margin = new Thickness(0, 0, 14, 0) }; r.Checked += (s, e) => { Recover.Source = l; tip(); }; pick.Children.Add(r); } Children.Add(pick); tip(); Children.Add(note);
            var deep = new CheckBox { Content = T("Busca profunda: procura pelo conteúdo. Serve para disco formatado ou corrompido, demora e perde os nomes", Pal.Tx), IsChecked = Recover.Deep, Margin = new Thickness(0, 8, 0, 8) }; deep.Checked += (s, e) => Recover.Deep = true; deep.Unchecked += (s, e) => Recover.Deep = false; Children.Add(deep);
            Children.Add(T("Só arquivos com este texto no nome (opcional)", Pal.Mut)); var q = new TextBox { Text = Recover.Filter, Width = 320, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 14 }; System.Windows.Automation.AutomationProperties.SetName(q, "Texto no nome"); q.TextChanged += (s, e) => Recover.Filter = q.Text; Children.Add(q);
            var to = T(Recover.Dest ?? "Nenhuma pasta escolhida. Precisa ser em outro disco", Pal.Tx); to.VerticalAlignment = VerticalAlignment.Center; to.Margin = new Thickness(14, 0, 0, 0); var w = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; w.Children.Add(btn("Escolher onde salvar", () => { using (var f = new System.Windows.Forms.FolderBrowserDialog { Description = "Escolha uma pasta em outro disco" }) if (f.ShowDialog() == System.Windows.Forms.DialogResult.OK) { Recover.Dest = f.SelectedPath; to.Text = f.SelectedPath; } })); w.Children.Add(to); Children.Add(w);
        }
        public void Work(bool on) { Donut.Work(on); for (int i = 1; i < Children.Count; i++) Children[i].IsEnabled = !on; } public void Advance(double p) { } public void Reload() { }
    }

    /// <summary>Escolha dos arquivos e pastas a destruir.</summary>
    public class ShredPanel : StackPanel, IToolView
    {
        readonly Ring ring = new Ring("Pronto"); readonly WrapPanel row = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        static void Add(IEnumerable<string> l) { foreach (var p in l) if (!Usb.Chosen.Contains(p, StringComparer.OrdinalIgnoreCase)) Usb.Chosen.Add(p); if (Maintenance.OnRefresh != null) Maintenance.OnRefresh(); }
        public ShredPanel(Func<string, Action, Button> btn)
        {
            Children.Add(ring); Action<Button> put = b => { b.Margin = new Thickness(7, 4, 10, 4); row.Children.Add(b); };
            put(btn("Escolher arquivos", () => { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Arquivos para apagar sem volta", DereferenceLinks = false }; if (d.ShowDialog() == true) Add(d.FileNames); })); put(btn("Escolher pasta", () => { using (var f = new System.Windows.Forms.FolderBrowserDialog { Description = "Pasta para apagar sem volta, com tudo o que há dentro", ShowNewFolderButton = false }) if (f.ShowDialog() == System.Windows.Forms.DialogResult.OK) Add(new[] { f.SelectedPath }); })); put(btn("Esvaziar lista", () => { Usb.Chosen.Clear(); Add(new string[0]); })); Children.Add(row);
        }
        public void Work(bool on) { ring.Work(on); row.IsEnabled = !on; } public void Advance(double p) { ring.Advance(p); } public void Reload() { }
    }

    public static class ViewData
    {
        public static DonutData Memory()
        {
            var m = new SystemInfo.MemStatus(); SystemInfo.GlobalMemoryStatusEx(m); double total = m.TotalPhys, free = m.AvailPhys; var g = Threats.Processes().Where(p => p.Pid > 4 && p.Private > 0).GroupBy(p => p.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Name.Substring(0, p.Name.Length - 4) : p.Name).Select(x => new Slice { Name = x.Key == "Memory Compression" ? "Memória comprimida" : x.Key, Value = x.Sum(p => (double)p.Private), Note = x.Count() > 1 ? "×" + x.Count() : null }).OrderByDescending(x => x.Value).ToList();
            var l = g.Take(6).ToList(); double rest = g.Skip(6).Sum(x => x.Value); if (rest > 0) l.Add(new Slice { Name = "Outros programas", Value = rest }); double sys = total - free - g.Sum(x => x.Value); if (sys > 0) l.Add(new Slice { Name = "Windows e áreas compartilhadas", Value = sys }); l.Add(new Slice { Name = "Disponível", Value = free, Tint = Donut.Free });
            return new DonutData(l, (100 * (total - free) / total).ToString("0") + "%", "em uso de " + Util.Bytes(total));
        }
        public static DonutData Drives()
        {
            var ds = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList(); var l = ds.Select(d => new Slice { Name = "Disco " + d.Name.Substring(0, 2) + " em uso", Value = d.TotalSize - d.TotalFreeSpace }).ToList(); double free = ds.Sum(d => (double)d.TotalFreeSpace), all = ds.Sum(d => (double)d.TotalSize); l.Add(new Slice { Name = "Livre", Value = free, Tint = Donut.Free }); return new DonutData(l, Util.Bytes(free), "livres de " + Util.Bytes(all));
        }
        public static DonutData Bytes(List<Item> i) { var on = i.Where(x => x.Checked).ToList(); var l = on.Select(x => new Slice { Name = x.Name, Value = x.Bytes }).ToList(); return new DonutData(l, Util.Bytes(on.Sum(x => (double)x.Bytes)), on.Count == 0 ? "nada selecionado" : "a liberar"); }
        public static DonutData Groups(List<Item> i) { var l = i.GroupBy(x => x.Key).Select(g => new Slice { Name = g.Key, Value = g.Count() }).OrderByDescending(x => x.Value).ToList(); return new DonutData(l, i.Count.ToString(), i.Count == 0 ? "nenhum problema" : i.Count == 1 ? "problema encontrado" : "problemas encontrados"); }
        public static List<Tuple<DateTime, string>> RestorePoints() { return Util.Wmi("SELECT CreationTime,Description FROM SystemRestore", @"root\default").Select(o => Tuple.Create(DateTime.ParseExact(o.S("CreationTime").Substring(0, 14), "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal), o.S("Description"))).ToList(); }
        public static List<Tuple<DateTime, string>> RegBackups() { return RegFix.Backups(null, CancellationToken.None).Select(i => { string n = Path.GetFileNameWithoutExtension(i.Key); return Tuple.Create(DateTime.ParseExact(n.Substring(0, 19), "yyyy-MM-dd HH-mm-ss", null), "antes de " + (n.Length > 20 ? n.Substring(20) : "reparo")); }).ToList(); }
        public static string DnsCount() { int n = Util.Wmi("SELECT Entry FROM MSFT_DNSClientCache", @"root\StandardCimv2").Count(); return n == 0 ? "Cache vazio: os próximos endereços serão consultados de novo." : n + " endereços guardados no cache."; }
        public static string IpInfo() { var o = Util.Wmi("SELECT IPAddress,DefaultIPGateway,DHCPEnabled FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled=TRUE").FirstOrDefault(x => x["DefaultIPGateway"] != null); return o == null ? "Sem endereço no momento." : "Endereço atual: " + ((string[])o["IPAddress"])[0] + " · roteador: " + ((string[])o["DefaultIPGateway"])[0] + (o.S("DHCPEnabled") == "True" ? " · automático (DHCP)" : " · IP fixo"); }
        public static string TcpInfo() { var o = Util.Wmi("SELECT AutoTuningLevelLocal FROM MSFT_NetTCPSetting WHERE SettingName='Internet'", @"root\StandardCimv2").FirstOrDefault(); if (o == null) return ""; string[] n = { "desativado", "muito restrito", "restrito", "normal", "experimental" }; int v = (int)o.D("AutoTuningLevelLocal"); return "Ajuste automático: " + (v >= 0 && v < n.Length ? n[v] : v.ToString()); }
    }
}
