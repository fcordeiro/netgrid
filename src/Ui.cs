using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace NetGrid
{
    public static class Ui
    {
        public static int Start(string[] a)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }; var w = new MainWindow(a);
            app.DispatcherUnhandledException += (s, e) => { e.Handled = true; try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "NetGrid-erro.txt"), e.Exception.ToString()); } catch { } if (a.Length > 0 && a[0] != "--atualizado") app.Shutdown(2); else MessageBox.Show("Algo falhou nesta operação:\n\n" + e.Exception.Message, "NetGrid"); };
            if (a.Length >= 2 && (a[0] == "--shots" || a[0] == "--auto")) w.Loaded += async (s, e) => { await w.Automate(Path.GetFullPath(a[1]), a[0] == "--auto", a.Length > 2 ? Path.GetFullPath(a[2]) : null); app.Shutdown(0); };
            if (a.Length >= 2 && a[0] == "--tools") w.Loaded += async (s, e) => { await w.Tour(Path.GetFullPath(a[1]), a.Length > 2 ? a[2] : null); app.Shutdown(0); };
            if (a.Length >= 2 && a[0] == "--festa") w.Loaded += async (s, e) => { await w.Party(Path.GetFullPath(a[1])); app.Shutdown(0); };
            return app.Run(w);
        }
    }

    public class MainWindow : Window
    {
        readonly Grid root, pages; readonly Dictionary<string, RadioButton> nav = new Dictionary<string, RadioButton>(); readonly Dictionary<string, FrameworkElement> page = new Dictionary<string, FrameworkElement>();
        static readonly string[] Names = { "Diagnóstico", "Relatório", "Jogos e portas", "Computador", "Desempenho", "Segurança", "Manutenção", "Ferramentas", "Sobre" };
        static readonly string Icons = "\uE9D9\uE9F9\uE7FC\uE977\uEC4A\uEA18\uE90F\uEC7A\uE946"; // Segoe MDL2 Assets, na ordem de Names
        /// <summary>Item do menu: ícone e nome herdam a cor do botão.</summary>
        static object NavLabel(int i, string text) { var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 0, 0, 0) }; p.Children.Add(new TextBlock { Text = Icons[i].ToString(), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Width = 30, VerticalAlignment = VerticalAlignment.Center }); p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }); return p; }
        static void NavTag(RadioButton b, int i, string text) { b.Content = NavLabel(i, text); System.Windows.Automation.AutomationProperties.SetName(b, text); }
        void NavTools(bool on, string except = null) { foreach (var n in Tool.Pages) if (n != except) nav[n].IsEnabled = on; }
        Report report; CancellationTokenSource scan, work; bool showAdvanced; Button advBtn;
        T F<T>(string n) where T : class { return root.FindName(n) as T; }

        public MainWindow(string[] a)
        {
            Title = "NetGrid"; Width = 1200; Height = 760; MinWidth = 980; MinHeight = 620; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Brushes.Black;
            Height = Math.Min(Height, SystemParameters.WorkArea.Height - 10); Width = Math.Min(Width, SystemParameters.WorkArea.Width - 10); MinHeight = Math.Min(MinHeight, Height); MinWidth = Math.Min(MinWidth, Width);
            // NETGRID_TELA=2560x1080: só nas fotos de teste, abre no tamanho pedido e sem tomar o foco.
            var big = (Environment.GetEnvironmentVariable("NETGRID_TELA") ?? "").Split('x'); int bw, bh; if (a.Length > 1 && big.Length == 2 && int.TryParse(big[0], out bw) && int.TryParse(big[1], out bh)) { MinWidth = MinHeight = 0; Width = bw; Height = bh; ShowActivated = false; }
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 48, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("main.xaml")) root = (Grid)XamlReader.Load(s); Content = root; pages = F<Grid>("Pages");
            foreach (var r in root.Resources.Keys) Resources[r] = root.Resources[r];
            var ico = Assembly.GetExecutingAssembly().GetManifestResourceStream("netgrid.ico"); if (ico != null) Icon = BitmapFrame.Create(ico, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            foreach (var n in new[] { "BtnClose", "BtnMax", "BtnMin" }) WindowChrome.SetIsHitTestVisibleInChrome(F<Button>(n), true);
            F<Button>("BtnClose").Click += (s, e) => Close(); F<Button>("BtnMin").Click += (s, e) => WindowState = WindowState.Minimized; F<Button>("BtnMax").Click += (s, e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            StateChanged += (s, e) => root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            foreach (var n in Names) { string k = n; var b = new RadioButton { GroupName = "nav" }; NavTag(b, Array.IndexOf(Names, n), n); b.Checked += (s, e) => Show(k); nav[n] = b; F<StackPanel>("Nav").Children.Add(b); }
            F<TextBlock>("AdminText").Text = "Versão " + App.Version + "\n" + (Util.IsAdmin ? "Modo administrador" : "Modo limitado");
            page["Diagnóstico"] = ScanPage(); foreach (var n in Tool.Pages) page[n] = ToolsPage(n); page["Sobre"] = AboutPage(); RefreshReport(); nav["Diagnóstico"].IsChecked = true;
            // Só no uso normal: as execuções automáticas não leem nem alteram o nome salvo.
            interactive = a.Length == 0 || a[0] == "--atualizado"; if (interactive) { tech.Text = Config.Get("tecnico") ?? ""; tech.LostFocus += (s, e) => SaveTech(); Closed += (s, e) => { SaveTech(); Music.Close(); }; }
            if (interactive) Loaded += (s, e) => { if (a.Length > 0) updText.Text = "Atualizado para a versão " + App.Version + "."; else if (Updater.Due) FindUpdate(false); };
            Closing += (s, e) => { if (work != null && MessageBox.Show(this, "Uma tarefa está em andamento. Interromper e sair?", "NetGrid", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; } if (work != null) work.Cancel(); if (scan != null) { e.Cancel = true; closing = true; scan.Cancel(); } };
        }
        bool closing;
        void Show(string n) { pages.Children.Clear(); pages.Children.Add(page[n]); Tool last; if (shown.TryGetValue(n, out last) && last != active) ShowTool(last); /* as páginas dividem os avisos de andamento: a que aparece reassume */ if (n == "Sobre") { scene.Restart(); if (interactive) Music.Play(); } else Music.Stop(); }

        // ---------- blocos ----------
        static TextBlock T(string s, double size = 14.5, Brush b = null, bool disp = false, Thickness m = default(Thickness)) { var t = new TextBlock { Text = s, FontSize = size, Foreground = b ?? Pal.Tx, TextWrapping = TextWrapping.Wrap, Margin = m }; if (disp) t.FontFamily = Pal.Disp; return t; }
        Button Btn(string s, Action a, bool primary = false) { var b = new Button { Content = s, HorizontalAlignment = HorizontalAlignment.Left }; if (primary) b.Style = (Style)Resources["Primary"]; if (a != null) b.Click += (x, e) => a(); return b; }
        static ScrollViewer Scroll(UIElement c) { return new ScrollViewer { Content = c, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; }
        static Border Card(UIElement c, Brush edge) { return new Border { Background = Pal.Panel, BorderBrush = edge, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(20, 14, 20, 16), Margin = new Thickness(0, 0, 0, 12), Child = c }; }
        static TextBlock Rich(string label, string text) { var t = T("", 14.5, null, false, new Thickness(0, 6, 0, 0)); t.Inlines.Add(new System.Windows.Documents.Run(label + " ") { Foreground = Pal.Cy }); t.Inlines.Add(text); return t; }

        static Grid Table(string[] head, IEnumerable<string[]> rows, bool mono, double[] w = null, Func<int, int, string, Brush> color = null)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) }; int n = head != null ? head.Length : rows.First().Length; var all = rows.ToList();
            for (int i = 0; i < n; i++) { double wt = w != null ? w[i] : Math.Min(40, Math.Max(7, all.Select(r => i < r.Length ? (r[i] ?? "").Length : 0).Concat(new[] { head == null ? 0 : head[i].Length }).Max())); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wt, GridUnitType.Star) }); }
            int y = 0; Action<string[], bool, int> add = (r, h, ri) => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var ln = new Border { BorderBrush = Pal.Line, BorderThickness = new Thickness(0, 0, 0, 1), Opacity = .6 }; Grid.SetRow(ln, y); Grid.SetColumnSpan(ln, n); g.Children.Add(ln); for (int i = 0; i < n && i < r.Length; i++) { var t = T(r[i] ?? "", h ? 13 : mono ? 12.5 : 14, h ? Pal.Mut : (color == null ? null : color(ri, i, r[i])) ?? Pal.Tx, false, new Thickness(0, 6, 14, 6)); if (mono && !h) t.FontFamily = Pal.Mono; Grid.SetRow(t, y); Grid.SetColumn(t, i); g.Children.Add(t); } y++; };
            if (head != null) add(head, true, -1); for (int k = 0; k < all.Count; k++) add(all[k], false, k); return g;
        }

        // ---------- diagnóstico ----------
        Disc disc; GridFloor floor; TextBlock[] stageMsg; TextBlock[] stageName; Button go; TextBox client, tech; StackPanel limited; TextBlock scanHint;
        FrameworkElement ScanPage()
        {
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3.2, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition()); floor = new GridFloor { OpacityMask = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, .22), new GradientStop(Colors.Black, .85), new GradientStop(Colors.Transparent, 1) }, 0) }; Grid.SetRow(floor, 1); g.Children.Add(floor);
            var c = new Grid { Margin = new Thickness(28, 8, 34, 24) }; c.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star) }); c.ColumnDefinitions.Add(new ColumnDefinition()); var st = new Stage(c); Grid.SetRowSpan(st, 2); g.Children.Add(st);
            var left = new DockPanel(); c.Children.Add(left); go = Btn("Iniciar diagnóstico", ToggleScan, true); go.HorizontalAlignment = HorizontalAlignment.Center; go.Margin = new Thickness(0, 10, 0, 14); DockPanel.SetDock(go, Dock.Bottom); left.Children.Add(go);
            disc = new Disc { Small = "Leva cerca de 1 minuto" }; left.Children.Add(disc);
            var right = new StackPanel { Margin = new Thickness(30, 8, 0, 0) }; Grid.SetColumn(right, 1); c.Children.Add(Scroll(right)); Grid.SetColumn(c.Children[1], 1);
            var id = new UniformGrid { Columns = 2 }; client = new TextBox(); tech = new TextBox(); foreach (var p in new[] { Tuple.Create("Cliente (opcional)", client), Tuple.Create("Técnico (opcional)", tech) }) { var s = new StackPanel { Margin = new Thickness(0, 0, 14, 0) }; s.Children.Add(T(p.Item1, 13, Pal.Mut)); System.Windows.Automation.AutomationProperties.SetName(p.Item2, p.Item1); s.Children.Add(p.Item2); id.Children.Add(s); } right.Children.Add(id);
            limited = new StackPanel { Margin = new Thickness(0, 18, 0, 0) }; if (!Util.IsAdmin) { var s = new StackPanel(); s.Children.Add(T("A análise de pacotes precisa de administrador", 15.5, Pal.Amb, true)); s.Children.Add(T("Sem ela, retransmissões, janela cheia e pacotes fora de ordem não são verificados.", 14, null, false, new Thickness(0, 3, 0, 10))); s.Children.Add(Btn("Reabrir como administrador", () => { if (Util.RestartAsAdmin()) Close(); })); limited.Children.Add(Card(s, Pal.Amb)); } right.Children.Add(limited);
            stageMsg = new TextBlock[8]; stageName = new TextBlock[8]; var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            for (int i = 0; i < 8; i++) { var r = new Grid { Margin = new Thickness(0, 0, 0, 9) }; r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) }); r.ColumnDefinitions.Add(new ColumnDefinition()); stageName[i] = T(ScanEngine.Stages[i], 15.5, Pal.Mut, true); stageMsg[i] = T("", 14, Pal.Mut); stageMsg[i].VerticalAlignment = VerticalAlignment.Bottom; Grid.SetColumn(stageMsg[i], 1); r.Children.Add(stageName[i]); r.Children.Add(stageMsg[i]); list.Children.Add(r); }
            right.Children.Add(list); scanHint = T("Os testes geram tráfego real: em internet móvel, podem consumir até 800 MB.", 13, Pal.Mut, false, new Thickness(0, 8, 0, 0)); right.Children.Add(scanHint); return g;
        }

        bool interactive; void SaveTech() { if (interactive) Config.Set("tecnico", tech.Text.Trim()); }
        async void ToggleScan() { if (scan != null) { scan.Cancel(); go.IsEnabled = false; go.Content = "Cancelando…"; return; } await RunScan(); if (closing) { closing = false; Close(); } else if (report != null && disc.Big != "Cancelado" && disc.Big != "Falhou") nav["Relatório"].IsChecked = true; }

        async Task RunScan()
        {
            scan = new CancellationTokenSource(); go.Content = "Cancelar"; NavTools(false); floor.Active = false; disc.Busy = true; disc.Core = Pal.CCy; disc.Big = "0%"; disc.Small = "";
            for (int i = 0; i < 8; i++) { disc.States[i] = StageState.Waiting; disc.Tint[i] = null; stageMsg[i].Text = ""; stageName[i].Foreground = Pal.Mut; }
            var e = new ScanEngine(); e.OnStage = (i, s, m) => Dispatcher.BeginInvoke(new Action(() => { if (scan == null) return; disc.States[i] = s; stageMsg[i].Text = m; stageMsg[i].Foreground = s == StageState.Skipped ? Pal.Mut : Pal.Tx; stageName[i].Foreground = s == StageState.Skipped ? Pal.Mut : Pal.Cy; int d = disc.States.Count(x => x == StageState.Done || x == StageState.Skipped); disc.Big = d * 100 / 8 + "%"; if (s == StageState.Running && i != 7 || i == 7 && d == 7) disc.Small = ScanEngine.Stages[i]; disc.InvalidateVisual(); }));
            string cn = client.Text.Trim(), tn = tech.Text.Trim(); SaveTech(); var ct = scan.Token;
            try
            {
                var r = await Task.Factory.StartNew(() => e.Run(cn, tn, ct), TaskCreationOptions.LongRunning); report = r; lastPdf = null; await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background); Finish(r); RefreshReport();
                try { ReportHtml.Save(r, lastHtml = Path.Combine(ReportHtml.DefaultFolder, ReportHtml.FileName(r))); } catch { lastHtml = null; } RefreshReport();
            }
            catch (OperationCanceledException) { disc.Big = "Cancelado"; disc.Small = ""; }
            catch (Exception x) { disc.Big = "Falhou"; disc.Small = x.Message; }
            finally { scan.Dispose(); scan = null; go.Content = "Repetir diagnóstico"; go.IsEnabled = true; NavTools(true); floor.Active = true; disc.Busy = false; disc.InvalidateVisual(); }
        }
        string lastHtml;
        void Finish(Report r)
        {
            int n = r.CountProblems; disc.Big = n == 0 ? "Tudo certo" : n.ToString(); disc.Small = n == 0 ? "" : r.Worst == Sev.Crit ? (n == 1 ? "problema encontrado" : "problemas encontrados") : n == 1 ? "ponto de atenção" : "pontos de atenção";
            disc.Core = Pal.SvC(r.Worst >= Sev.Warn ? r.Worst : Sev.Ok); Tints(r);
        }
        void Tints(Report r)
        {
            string[][] ids = { new[] { "memoria", "cpu", "disco-saude", "disco-cheio", "hd", "reinicio", "proxy", "vpn", "autotuning" }, new[] { "sem-link", "wifi-fraco", "wifi-24", "wifi-canal", "cabo-100", "half-duplex", "nic-erros", "rede-local" }, new[] { "sem-internet", "perda-provedor", "latencia", "oscilacao", "mtu" }, new[] { "dns-falha", "dns-lento" }, new[] { "congestionamento", "velocidade" }, new[] { "jogos-fora", "jogos-parcial" }, new[] { "udp", "nat", "nat-duplo" }, new[] { "retransmissao", "janela", "fora-de-ordem" } };
            for (int i = 0; i < 8; i++) { var s = r.Findings.Where(f => ids[i].Contains(f.Id)).Select(f => f.Severity).DefaultIfEmpty(Sev.Ok).Max(); if (s >= Sev.Warn) { disc.Tint[i] = Pal.SvC(s); stageName[i].Foreground = Pal.Sv(s); } }
        }

        // ---------- relatório ----------
        void RefreshReport()
        {
            page["Relatório"] = report == null ? Empty("O relatório aparece aqui depois do diagnóstico.") : ReportPage(); page["Jogos e portas"] = report == null ? Empty("Rode o diagnóstico para testar as redes de jogos e as portas.") : GamesPage(); page["Computador"] = report == null ? Empty("Rode o diagnóstico para identificar o hardware, o sistema e a conexão.") : MachinePage();
            var cur = Names.FirstOrDefault(n => nav[n].IsChecked == true); if (cur != null) Show(cur);
        }
        FrameworkElement Empty(string s) { var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420 }; p.Children.Add(T(s, 18, Pal.Mut, true, new Thickness(0, 0, 0, 18))); p.Children.Add(Btn("Ir para o diagnóstico", () => nav["Diagnóstico"].IsChecked = true)); return p; }
        static Duo Body() { return new Duo { Margin = new Thickness(36, 12, 40, 40), Rest = Duo.Full, Wide = 1400, Single = 980, Column = 900 }; }

        FrameworkElement ReportPage()
        {
            var r = report; var p = Body(); p.Children.Add(T(Diagnosis.Headline(r), 34, r.Worst >= Sev.Warn ? Pal.Sv(r.Worst) : Pal.Tx, true)); p.Children.Add(T(Diagnosis.Summary(r), 16, null, false, new Thickness(0, 4, 0, 14)));
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 24) }; p.Children.Add(bar); Action<Button> ab = b => { b.Margin = new Thickness(0, 0, 10, 8); bar.Children.Add(b); };
            if (lastHtml != null) ab(Btn("Abrir relatório para o cliente", () => Util.Open(lastHtml))); ab(Btn("Salvar em PDF…", SavePdf)); if (lastPdf != null) ab(Btn("Abrir PDF", () => Util.Open(lastPdf))); ab(Btn("Salvar como…", SaveAs));
            p.Children.Add(Duo.At(Duo.Left, new PathView { R = r, Margin = new Thickness(0, 0, 0, 18) })); var mt = Duo.At(Duo.Right, new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, 0, 26) }); foreach (var m in Technical.Metrics(r)) { var s = new StackPanel(); s.Children.Add(T(m[0], 13, Pal.Mut)); var v = T("", 28, null, true); v.Inlines.Add(m[1]); v.Inlines.Add(new System.Windows.Documents.Run(" " + m[2]) { FontSize = 14, Foreground = Pal.Mut }); s.Children.Add(v); mt.Children.Add(s); } p.Children.Add(mt); p.Children.Add(Duo.Break()); int side = Duo.Right;
            foreach (var f in r.Findings) { var s = new StackPanel(); s.Children.Add(T(Technical.SevText(f.Severity), 13, Pal.Sv(f.Severity))); s.Children.Add(T(f.Title, 19, null, true, new Thickness(0, 1, 0, 2))); s.Children.Add(T(f.What)); s.Children.Add(Rich("O que isso causa:", f.Effect)); s.Children.Add(Rich("O que fazer:", f.Fix)); if (showAdvanced) { s.Children.Add(T("Confiança " + f.Confidence + (f.Evidence.Count > 0 ? "\n" + string.Join("\n", f.Evidence) : ""), 12.5, Pal.Mut, false, new Thickness(0, 10, 0, 0))); ((TextBlock)s.Children[s.Children.Count - 1]).FontFamily = Pal.Mono; } p.Children.Add(Duo.At(side = Duo.Left + Duo.Right - side, Card(s, Pal.Sv(f.Severity)))); }
            Duo adv = null; var tg = Btn(showAdvanced ? "Ocultar detalhes técnicos" : "Avançado: detalhes técnicos", null); tg.Margin = new Thickness(0, 14, 0, 0); tg.Click += (s, e) => { showAdvanced = !showAdvanced; double off = ((ScrollViewer)page["Relatório"]).VerticalOffset; page["Relatório"] = ReportPage(); Show("Relatório"); ((ScrollViewer)page["Relatório"]).ScrollToVerticalOffset(off); }; p.Children.Add(tg); advBtn = tg;
            if (showAdvanced)
            {
                adv = new Duo { Margin = new Thickness(0, 10, 0, 0), Rest = Duo.Full, Wide = p.Wide, Single = p.Single, Column = p.Column }; p.Children.Add(adv);
                if (r.PcapPath != null && File.Exists(r.PcapPath)) { adv.Children.Add(T("Abrir no Wireshark com o filtro aplicado", 17, Pal.Cy, true, new Thickness(0, 12, 0, 8))); var wb = new WrapPanel(); foreach (var f in Tshark.Filters) { string q = f[0]; var b = Btn(f[1], () => Tshark.OpenGui(r.PcapPath, q)); b.FontSize = 13.5; b.ToolTip = "Filtro: " + q; b.Margin = new Thickness(0, 0, 8, 8); wb.Children.Add(b); } var sv = Btn("Salvar captura…", SavePcap); sv.Margin = new Thickness(0, 0, 8, 8); wb.Children.Add(sv); adv.Children.Add(wb); adv.Children.Add(T("A captura contém tráfego do cliente e é apagada quando o NetGrid fecha.", 13, Pal.Mut)); }
                var tr = new Trace(); var best = r.Internet.FirstOrDefault(x => x.Answered); if (best != null) { adv.Children.Add(T("Tempo de resposta: em repouso (ciano), baixando (branco) e enviando (âmbar)", 17, Pal.Cy, true, new Thickness(0, 20, 0, 8))); tr.Add(Pal.CCy, best.Samples); if (r.Speed.DownPing != null) tr.Add(Pal.CTx, r.Speed.DownPing.Samples); if (r.Speed.UpPing != null) tr.Add(Pal.CAmb, r.Speed.UpPing.Samples); adv.Children.Add(tr); }
                adv.Children.Add(new Border { Height = 26 }); int hl = 0, hr = 0; foreach (var s in Technical.Sections(r)) { var q = new StackPanel { Margin = new Thickness(0, 0, 0, 26) }; q.Children.Add(T(s.Title, 17, Pal.Cy, true)); if (s.Note != null) q.Children.Add(T(s.Note, 13, Pal.Mut, false, new Thickness(0, 2, 0, 0))); if (s.Rows.Count > 0) q.Children.Add(Table(s.Head, s.Rows, true)); /* cada seção vai para a coluna mais curta */ if (s.Head != null && s.Head.Length > 5 && s.Rows.Count > 12) { hl = hr = 0; adv.Children.Add(Duo.At(Duo.Full, q)); continue; } bool lf = hl <= hr; if (lf) hl += s.Rows.Count + 4; else hr += s.Rows.Count + 4; adv.Children.Add(Duo.At(lf ? Duo.Left : Duo.Right, q)); }
            }
            return Scroll(p);
        }
        void SaveAs() { var d = new Microsoft.Win32.SaveFileDialog { FileName = ReportHtml.FileName(report), Filter = "Relatório HTML|*.html|Dados técnicos (JSON)|*.json" }; if (d.ShowDialog(this) != true) return; if (d.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) App.SaveJson(report, d.FileName); else ReportHtml.Save(report, d.FileName); }
        string lastPdf;
        void SavePdf()
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = Path.ChangeExtension(ReportHtml.FileName(report), ".pdf"), InitialDirectory = ReportHtml.DefaultFolder, Filter = "PDF para o cliente|*.pdf|PDF completo, com os detalhes técnicos|*.pdf", FilterIndex = showAdvanced ? 2 : 1 }; if (d.ShowDialog(this) != true) return;
            try { ReportPdf.Save(report, d.FileName, d.FilterIndex == 2); lastPdf = d.FileName; RefreshReport(); }
            catch (IOException) { MessageBox.Show(this, "O PDF não foi salvo. Se um arquivo com este nome estiver aberto, feche-o e tente de novo, ou escolha outro nome.", "NetGrid"); }
            catch (UnauthorizedAccessException) { MessageBox.Show(this, "O Windows não permite gravar nesta pasta. Escolha outra, como Documentos.", "NetGrid"); }
        }
        void SavePcap() { var d = new Microsoft.Win32.SaveFileDialog { FileName = Path.ChangeExtension(ReportHtml.FileName(report), ".pcap"), Filter = "Captura|*.pcap" }; if (d.ShowDialog(this) == true) File.Copy(report.PcapPath, d.FileName, true); }

        FrameworkElement GamesPage()
        {
            var r = report; var p = Body(); int ok = r.Services.Count(s => s.Status == "Conectado"); p.Children.Add(T(ok == r.Services.Count ? "Todas as redes de jogos conectaram" : ok + " de " + r.Services.Count + " redes de jogos conectaram", 30, null, true)); p.Children.Add(T("O tempo é até o servidor mais próximo de cada serviço (login, loja, conteúdo). A partida roda em outros servidores: para ela, use a estimativa por região.", 14, Pal.Mut, false, new Thickness(0, 4, 0, 10)));
            var reg = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) }; foreach (var e in r.Regions) { var s = new StackPanel { Margin = new Thickness(0, 0, 44, 0) }; s.Children.Add(T("Partidas em " + e.Role, 13, Pal.Mut)); s.Children.Add(T(e.Ok ? Util.Ms(e.TcpMs) : "sem resposta", 26, e.Ok && e.TcpMs < 60 ? Pal.Cy : e.Ok && e.TcpMs < 120 ? Pal.Tx : Pal.Amb, true)); reg.Children.Add(s); } p.Children.Add(reg);
            p.Children.Add(Duo.At(Duo.Left, Table(new[] { "Serviço", "Situação", "Resposta", "Portas que o serviço usa" }, r.Services.Select(s => new[] { s.Name, s.Status, s.BestMs > 0 ? Util.Ms(s.BestMs) : "—", s.Ports }), false, new double[] { 23, 13, 10, 54 }, (i, c, s) => c == 1 ? (s == "Conectado" ? Pal.Cy : s == "Parcial" ? Pal.Info : Pal.Amb) : c == 3 ? Pal.Mut : null)));
            p.Rest = Duo.Right; foreach (UIElement x in p.Children) if (!(x is Grid)) Duo.At(Duo.Full, x); p.Children.Add(T("NAT e abertura de portas", 21, Pal.Cy, true, new Thickness(0, 34, 0, 0))); var n = r.Nat; p.Children.Add(Table(null, new List<string[]> { new[] { "Tipo de NAT", n.Summary }, new[] { "UDP (partidas e voz)", n.UdpOk ? "Funciona" : "Sem resposta" }, new[] { "UPnP no roteador", n.Upnp ? "Ativo: jogos abrem portas sozinhos" + (string.IsNullOrEmpty(n.RouterName) ? "" : " (" + n.RouterName + ")") : "Sem resposta: pode estar desligado" }, new[] { "IP compartilhado (CGNAT)", n.Cgnat ? "Sim: não é possível abrir portas para a internet" : "Não detectado" }, new[] { "Roteadores em sequência", n.DoubleNat ? "Sim (NAT duplo)" : "Não detectado" }, new[] { "IP visto pela internet", n.PublicIp ?? "não obtido" } }, false, new double[] { 30, 70 }, (i, c, s) => c == 0 ? Pal.Mut : null));
            p.Children.Add(T("Portas abertas nesta máquina", 21, Pal.Cy, true, new Thickness(0, 34, 0, 0))); p.Children.Add(T("Programas aguardando conexão. “Rede local” significa que outros aparelhos da casa alcançam a porta, se o firewall permitir. Só um teste feito de fora confirma se ela está aberta para a internet.", 14, Pal.Mut, false, new Thickness(0, 2, 0, 0)));
            var po = r.Ports.Where(x => x.Exposed && (x.Port < 49152 || x.Risky)).ToList(); if (po.Count > 0) p.Children.Add(Table(new[] { "Porta", "Programa", "Descrição" }, po.Select(x => new[] { x.Port + "", x.Process, x.Note }), false, new double[] { 12, 36, 52 }, (i, c, s) => po[i].Risky ? Pal.Amb : null)); return Scroll(p);
        }
        FrameworkElement MachinePage()
        {
            var p = Body(); p.Children.Add(Duo.At(Duo.Left, T((report.Machine.Maker + " " + report.Machine.Model).Trim(), 30, null, true))); p.Children.Add(Duo.At(Duo.Left, Table(null, Technical.MachineRows(report), false, new double[] { 24, 76 }, (i, c, s) => c == 0 ? Pal.Mut : null)));
            p.Children.Add(Duo.At(Duo.Right, T(NetInfo.TipoLongo(report.Link), 21, Pal.Cy, true, new Thickness(0, 34, 0, 0)))); var s2 = Technical.Sections(report).First(s => s.Title == "Placa e conexão"); p.Children.Add(Duo.At(Duo.Right, Table(null, s2.Rows, false, new double[] { 24, 76 }, (i, c, s) => c == 0 ? Pal.Mut : null))); return Scroll(p);
        }

        // ---------- manutenção ----------
        StackPanel detail; Tool active; readonly Dictionary<string, StackPanel> panes = new Dictionary<string, StackPanel>(); readonly Dictionary<string, Tool> shown = new Dictionary<string, Tool>();
        FrameworkElement ToolsPage(string which)
        {
            var g = new Grid { Margin = new Thickness(36, 12, 40, 24) }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(268) }); g.ColumnDefinitions.Add(new ColumnDefinition()); var left = new StackPanel(); g.Children.Add(Scroll(left)); string grp = null; var detail = panes[which] = new Duo { Margin = new Thickness(32, 4, 10, 0), Stick = true }; var sc = Scroll(detail); Grid.SetColumn(sc, 1); g.Children.Add(sc);
            foreach (var t in Maintenance.Tools().Where(x => x.Page == which && !x.Hidden)) { if (t.Group != grp) { left.Children.Add(T(t.Group, 13, Pal.Mut, false, new Thickness(0, grp == null ? 2 : 14, 0, 2))); grp = t.Group; } var tool = t; var b = new RadioButton { Content = t.Name, GroupName = "tools " + which, FontSize = 14.5, Height = 34 }; b.Checked += (s, e) => ShowTool(tool); toolBtn[t.Name] = b; left.Children.Add(b); }
            detail.Children.Add(T("Escolha uma ferramenta ao lado.", 18, Pal.Mut, true)); return g;
        }
        readonly Dictionary<string, RadioButton> toolBtn = new Dictionary<string, RadioButton>();

        Celebration party; bool mapped;
        void Celebrate(Summary s, int seed = 0) { EndParty(); party = new Celebration(s, Btn, EndParty, seed == 0 ? Environment.TickCount | 2 : seed); Grid.SetRowSpan(party, 2); Grid.SetColumnSpan(party, 2); WindowChrome.SetIsHitTestVisibleInChrome(party, true); root.Children.Add(party); }
        void EndParty() { if (party == null) return; root.Children.Remove(party); party = null; }

        void ShowTool(Tool t)
        {
            EndParty(); detail = panes[t.Page]; active = shown[t.Page] = t; detail.Children.Clear(); detail.Children.Add(Duo.At(Duo.Full, T(t.Name, 28, null, true))); detail.Children.Add(Duo.At(Duo.Full, T(t.What, 15, null, false, new Thickness(0, 4, 0, 14))));
            viz = null; mainBtn = null; ready = t.Already == null; if (t.View != null && (Util.IsAdmin || !t.Admin || !(t.Name.StartsWith("Otimizar")))) { viz = t.View((s, a) => Btn(s, a)); detail.Children.Add(viz); }
            if (t.Admin && !Util.IsAdmin) { var s = new StackPanel(); s.Children.Add(T("Esta ferramenta precisa de administrador.", 15, Pal.Amb, false, new Thickness(0, 0, 0, 10))); s.Children.Add(Btn("Reabrir como administrador", () => { if (Util.RestartAsAdmin()) Close(); })); detail.Children.Add(Card(s, Pal.Amb)); if (t.Status != null) Status(t); if (viz is IToolView) ((IToolView)viz).Reload(); return; }
            if (t.Status != null) Status(t);
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 12) }; var act = new WrapPanel(); var box = new TextBox { IsReadOnly = true, FontFamily = Pal.Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed }; System.Windows.Automation.AutomationProperties.SetName(box, "Andamento"); detail.Children.Add(list); detail.Children.Add(act); var beam = new Beam { Visibility = Visibility.Collapsed }; detail.Children.Add(beam); detail.Children.Add(box); List<Item> items = null;
            // Em janela larga, a lista ocupa a segunda coluna. Quando ela é curta ou não existe, quem vai para lá são as mensagens.
            Action<bool> sides = l => { Duo.At(l ? Duo.Right : Duo.Left, list); Duo.At(l ? Duo.Left : Duo.Right, box); }; sides(t.List != null && !t.Auto);
            Maintenance.OnProgress = p => Dispatcher.BeginInvoke(new Action(() => { beam.Set(p); if (viz is IToolView) ((IToolView)viz).Advance(p); })); Maintenance.OnShow = d => Dispatcher.BeginInvoke(new Action(() => { var o = Rosca(viz); if (o != null) { o.Hold = true; o.Set(d.Slices, d.Big, d.Small); } })); Maintenance.OnFound = (w, c, x) => Dispatcher.BeginInvoke(new Action(() => { if (viz is Radar) ((Radar)viz).Found(w, c, x); }));
            Maintenance.OnDone = s => Dispatcher.BeginInvoke(new Action(() => Celebrate(s)));
            Action chart = () => { var o = Rosca(viz); if (o == null || t.Chart == null) return; o.Hold = items != null; if (items == null) { o.Reload(); return; } if (t.Chart == ViewData.Groups) o.Format = v => v.ToString("0"); var d = t.Chart(items); o.Set(d.Slices, d.Big, d.Small); };
            Action<string> log = s => Dispatcher.BeginInvoke(new Action(() => { box.Visibility = Visibility.Visible; if (box.LineCount > 600) box.Clear(); box.AppendText((box.Text == "" ? "" : "\n") + s); box.ScrollToEnd(); }));
            Action idle = null; Func<Func<CancellationToken, Task>, Task<bool>> run = async f =>
            {
                bool good = false; work = new CancellationTokenSource(); beam.Begin(); beam.Visibility = Visibility.Visible; if (viz is IToolView) ((IToolView)viz).Work(true); act.Children.Clear(); Button halt = null; halt = Btn(t.Stop ?? "Interromper", () => { if (work != null) work.Cancel(); if (t.Stop != null) halt.IsEnabled = false; }, t.Stop != null); act.Children.Add(halt); foreach (var b in toolBtn.Values) b.IsEnabled = false; list.IsEnabled = false; nav["Diagnóstico"].IsEnabled = false; NavTools(false, t.Page);
                try { await f(work.Token); good = true; } catch (OperationCanceledException) { log("Interrompido."); } catch (Exception e) { log("Não foi possível concluir. " + e.Message); }
                finally { work.Dispose(); work = null; foreach (var b in toolBtn.Values) b.IsEnabled = true; list.IsEnabled = true; nav["Diagnóstico"].IsEnabled = true; NavTools(true); beam.Visibility = Visibility.Collapsed; if (viz is IToolView) { ((IToolView)viz).Work(false); } }
                return good;
            };
            Func<Task> scanList = async () =>
            {
                list.Children.Clear(); items = null; box.Clear(); await run(async ct => { var l = await Task.Factory.StartNew(() => t.List(log, ct), TaskCreationOptions.LongRunning); items = l; });
                if (items != null) { if (items.Count == 0 && !t.Auto && t.List != Recover.List) log("Nada encontrado: está tudo em dia."); if (t.Auto) box.Visibility = Visibility.Collapsed; sides(items.Count > 3 || items.Any(i => i.Items != null)); foreach (var i in items) { var it = i; if (i.Items != null) { list.Children.Add(new CategoryRow(i, (x, a) => Btn(x, a), chart)); continue; } var s = new StackPanel(); s.Children.Add(T(i.Name, 14.5, i.Sev >= Sev.Warn ? Pal.Sv(i.Sev) : null)); if (!string.IsNullOrEmpty(i.Detail)) s.Children.Add(T(i.Detail, 13, Pal.Mut)); if (i.Locked) { s.Margin = new Thickness(28, 0, 0, 9); list.Children.Add(s); continue; } var c = new CheckBox { Content = s, IsChecked = i.Checked, Margin = new Thickness(0, 0, 0, 9) }; c.Checked += (x, e) => { it.Checked = true; chart(); }; c.Unchecked += (x, e) => { it.Checked = false; chart(); }; list.Children.Add(c); } chart(); }
                idle();
            };
            lastScan = scanList; Maintenance.OnReset = () => { if (work == null) ShowTool(t); }; Maintenance.OnRefresh = () => { if (work == null) { var _ = scanList(); } };
            Maintenance.OnDo = async f => { if (work != null) return; box.Clear(); await run(ct => Task.Factory.StartNew(() => f(log), TaskCreationOptions.LongRunning)); if (viz is IToolView) ((IToolView)viz).Reload(); idle(); };
            Action link = () => { if (t.Back != null) { var k = Btn("Voltar", () => ShowTool(Maintenance.Tools().First(x => x.Name == t.Back))); k.VerticalAlignment = VerticalAlignment.Center; k.Margin = new Thickness(18, 0, 0, 0); act.Children.Add(k); } if (t.Name == "O que ocupa o disco" && mapped) { var k = Btn("Limpar", () => { ShowTool(Maintenance.Tools().First(x => x.Name == Maintenance.CleanName)); var _ = lastScan(); }, true); k.Margin = new Thickness(18, 0, 0, 0); act.Children.Add(k); } if (t.Link == null) return; var b = Btn(t.Link, () => toolBtn[t.Link].IsChecked = true); b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(18, 0, 0, 0); act.Children.Add(b); };
            idle = () =>
            {
                act.Children.Clear(); if (viz is ForeignPanel) return; if (t.List != null && items == null) { act.Children.Add(Btn(t.Find ?? "Procurar", () => { var _ = scanList(); }, true)); link(); return; } if (t.List != null && t.Auto && items.Count == 0) return; if (t.List != null && items.All(i => i.Locked)) { act.Children.Add(Btn(t.Find == null ? "Procurar de novo" : t.Find + " de novo", () => { var _ = scanList(); })); link(); return; }
                Action start = async () => { var sel = items == null ? null : items.Where(i => i.Checked).ToList(); bool good = await run(ct => Task.Factory.StartNew(() => t.Run(sel, log, ct), TaskCreationOptions.LongRunning)); if (good) log("Concluído."); if (good && t.Name == "O que ocupa o disco") { mapped = true; var __ = Dispatcher.BeginInvoke(new Action(box.ScrollToHome)); } if (t.Already != null) Status(t, false); if (viz is IToolView) ((IToolView)viz).Reload(); if (viz is ShieldView || t.Refresh || t.List == Usb.ShredList || t.List == Usb.WipeList || t.List == Quarantine.List) { /* a ação mudou o que a lista e o gráfico mostram: relê, mantendo as mensagens */ await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); string said = box.Text; await scanList(); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); box.Text = said + (items == null && box.Text != "" ? "\n" + box.Text : ""); box.Visibility = box.Text == "" ? Visibility.Collapsed : Visibility.Visible; box.ScrollToEnd(); return; } if (t.List != null && !t.Auto) { items = null; list.Children.Clear(); if (viz is LiveDonut) { ((LiveDonut)viz).Hold = false; ((LiveDonut)viz).Reload(); } } idle(); };
                mainBtn = Btn(t.Button, () => { if (items != null && !items.Any(i => i.Checked)) { log("Selecione pelo menos um item."); return; } var picked = items == null ? null : items.Where(i => i.Checked).ToList(); string ask = t.Ask != null ? t.Ask(picked) : t.Confirm, word = t.AskWord != null ? t.AskWord(picked) : t.Word; if (ask == null) { start(); return; } list.IsEnabled = false; /* o que foi confirmado é o que está marcado */ act.Children.Clear(); var s = new StackPanel(); s.Children.Add(T(ask, 14.5, null, false, new Thickness(0, 0, 0, 12))); var w = new WrapPanel(); var y = Btn(t.Button, start, true); y.Margin = new Thickness(7, 7, 20, 7); w.Children.Add(y); var n = Btn("Voltar", () => { list.IsEnabled = true; idle(); }); n.VerticalAlignment = VerticalAlignment.Center; w.Children.Add(n); if (word != null) { y.IsEnabled = false; s.Children.Add(T("Para confirmar, digite " + word, 14.5, Pal.Amb)); var k = new TextBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 16, Margin = new Thickness(0, 4, 0, 10) }; System.Windows.Automation.AutomationProperties.SetName(k, "Confirmação"); k.TextChanged += (x, e) => y.IsEnabled = k.Text.Trim().ToUpperInvariant() == word; s.Children.Add(k); } s.Children.Add(w); act.Children.Add(Card(s, word != null ? Pal.Red : Pal.Amb)); }, true); mainBtn.IsEnabled = ready; if (t.Already != null && already) mainBtn.Content = t.AlreadyText; act.Children.Add(mainBtn); link();
            };
            if (t.Auto) { var _ = scanList(); } else idle();
        }
        static LiveDonut Rosca(FrameworkElement v) { return v as LiveDonut ?? (v is IHasDonut ? ((IHasDonut)v).Donut : null); }
        FrameworkElement viz; Button mainBtn; bool ready, already; TextBlock statusText;
        async void Status(Tool t, bool fresh = true)
        {
            if (fresh) { already = false; statusText = T("Consultando…", 15, Pal.Cy, false, new Thickness(0, 0, 0, 14)); detail.Children.Add(statusText); } var x = statusText; string s; try { s = await Task.Run(t.Status); } catch { s = "Situação: não foi possível consultar"; }
            x.Text = s; if (x != statusText || t.Already == null) return; already = t.Already(s); ready = !already; if (mainBtn != null) { mainBtn.IsEnabled = ready; mainBtn.Content = already ? t.AlreadyText : t.Button; } var tv = viz as TrimView; if (tv != null) { tv.On = already ? true : s.Contains("desativado") ? false : (bool?)null; tv.InvalidateVisual(); }
        }

        // ---------- sobre e atualização ----------
        AboutScene scene; TextBlock updText; Button updBtn; UpdateInfo update; bool updating;
        FrameworkElement AboutPage()
        {
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2.1, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition());
            var f = new GridFloor { OpacityMask = floor.OpacityMask }; Grid.SetRow(f, 1); g.Children.Add(f); scene = new AboutScene(); g.Children.Add(scene);
            var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 900 }; Grid.SetRow(p, 1); g.Children.Add(p);
            var links = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center }; Action<Button> add = b => { b.Margin = new Thickness(8, 4, 8, 4); links.Children.Add(b); };
            var site = Btn("fernandojcordeiro.com.br", () => Util.Open(App.Site), true); site.ToolTip = App.Site; add(site); var gh = Btn("Código no GitHub", () => Util.Open(App.RepoUrl)); gh.VerticalAlignment = VerticalAlignment.Center; add(gh);
            updBtn = Btn("Buscar atualizações", () => { if (update == null) FindUpdate(true); else InstallUpdate(); }); updBtn.VerticalAlignment = VerticalAlignment.Center; add(updBtn); Button mu = null; Func<string> mt = () => Music.Enabled ? "Desligar música" : "Ligar música"; mu = Btn(mt(), () => { Music.Enabled = !Music.Enabled; if (Music.Enabled) Music.Play(); else Music.Stop(); mu.Content = mt(); }); mu.VerticalAlignment = VerticalAlignment.Center; add(mu); p.Children.Add(links);
            var l = Updater.LastCheck; updText = T(l == null ? "A busca automática acontece uma vez por semana, ao abrir o programa." : "Última busca em " + l.Value.ToLocalTime().ToString("dd/MM/yyyy 'às' HH:mm") + ". A próxima automática é 7 dias depois.", 14, Pal.Tx, false, new Thickness(0, 12, 0, 0)); updText.TextAlignment = TextAlignment.Center; p.Children.Add(updText);
            var lic = T("© 2026 Fernando J. Cordeiro. Uso, cópia e modificação livres para fins não comerciais (PolyForm Noncommercial 1.0.0). Análise de pacotes por Wireshark, sob licença GPL.", 12.5, Pal.Mut, false, new Thickness(0, 10, 0, 0)); lic.TextAlignment = TextAlignment.Center; p.Children.Add(lic); return g;
        }
        async void FindUpdate(bool manual)
        {
            if (updating) return; updating = true; updBtn.IsEnabled = false; if (manual) updText.Text = "Procurando…";
            try { update = await Task.Run(() => Updater.Check()); if (update != null) { updText.Text = "A versão " + update.Version + " está disponível (" + Util.Bytes(update.Size) + ")."; updBtn.Content = "Atualizar e reiniciar"; NavTag(nav["Sobre"], Names.Length - 1, "Sobre  •  novo"); } else updText.Text = "Você já tem a versão mais nova (" + App.Version + ")."; }
            catch (Exception e) { if (manual) updText.Text = "Não foi possível procurar: " + e.Message + (e.Message.EndsWith(".") ? "" : ".") + " Confira a internet e tente de novo."; }
            finally { updating = false; updBtn.IsEnabled = true; }
        }
        async void InstallUpdate()
        {
            if (updating) return; if (scan != null || work != null) { updText.Text = "Espere o teste ou a manutenção terminar para atualizar."; return; } updating = true; updBtn.IsEnabled = false; foreach (var b in nav.Values) b.IsEnabled = false;
            try { await Task.Run(() => Updater.Install(update, v => Dispatcher.BeginInvoke(new Action(() => { if (updating) updText.Text = "Baixando " + v + "%"; })))); Updater.Restart(); Application.Current.Shutdown(0); }
            catch (Exception e) { updating = false; updBtn.IsEnabled = true; foreach (var b in nav.Values) b.IsEnabled = true; updText.Text = "A atualização não foi instalada: " + e.Message; }
        }

        // ---------- automação de teste ----------
        Func<Task> lastScan;
        /// <summary>Percorre os menus de ferramentas e fotografa cada ferramenta. Só executa buscas e a análise do disco, que apenas leem.</summary>
        public async Task Tour(string dir, string only)
        {
            Directory.CreateDirectory(dir); await Task.Delay(700); int n = 0;
            foreach (var t in Maintenance.Tools())
            {
                n++; if (t.Hidden) { if (only != null && only.Split(';').Contains("!" + t.Name)) await TourClean(dir, t); continue; } if (only != null && !only.Split(';').Any(x => x.TrimStart('!', '+') == t.Name)) continue; bool force = only != null && only.Split(';').Contains("!" + t.Name);
                string f = n.ToString("00") + "-" + t.Name.Replace("/", "-"); bool apply = only != null && only.Split(';').Contains("+" + t.Name); force |= apply; lastScan = null; nav[t.Page].IsChecked = true; toolBtn[t.Name].IsChecked = true; await Task.Delay(2600); while (work != null) await Task.Delay(200); await Task.Delay(t.Name == "Otimizar ou desfragmentar" ? 12000 : 1200); Shot(dir, f);
                bool find = t.Name == "Limpeza de disco" || t.Name == "Inspeção de ameaças" || t.Name == "Reparar o registro" || force && t.List != null, run = force && t.List == null || t.Name == "O que ocupa o disco"; if (!find && !run || t.Admin && !Util.IsAdmin) continue;
                if (viz is ForeignPanel) Foreign.Pick = Environment.GetEnvironmentVariable("NETGRID_CAPTURA"); // só nas fotos: dispensa a janela de escolher arquivo
                if (find) { var _ = lastScan(); } else mainBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(2500); Shot(dir, f + "-durante"); for (int k = 1; work != null; k++) { await Task.Delay(200); if (t.Stop != null && k == 100) work.Cancel(); if (force && k % 75 == 0) Shot(dir, f + "-durante-" + k / 75); } await Task.Delay(1800); Shot(dir, f + "-fim");
                var dp = viz as DnsPanel; if (apply && dp != null) foreach (var b in new[] { "Usar o DNS padrão", "Desfazer a última troca" }) { /* + na frente do nome: troca o DNS e desfaz */ var k = dp.Find(b); if (k == null) throw new InvalidOperationException("Falta o botão " + b); k.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(500); while (work != null) await Task.Delay(200); await Task.Delay(2500); ((ScrollViewer)detail.Parent).ScrollToEnd(); await Task.Delay(300); Shot(dir, f + "-" + b); ((ScrollViewer)detail.Parent).ScrollToHome(); await Task.Delay(300); Shot(dir, f + "-" + b + "-topo"); }
            }
        }
        /// <summary>Fotografa as categorias e a confirmação da limpeza. Nunca confirma: só procura.</summary>
        async Task TourClean(string dir, Tool t)
        {
            nav[t.Page].IsChecked = true; ShowTool(t); var _ = lastScan(); await Task.Delay(1500); Shot(dir, "limpar-durante"); while (work != null) await Task.Delay(200); await Task.Delay(1800); var sv = (ScrollViewer)detail.Parent; Shot(dir, "limpar-1"); sv.ScrollToEnd(); await Task.Delay(300); Shot(dir, "limpar-2");
            var rows = detail.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<CategoryRow>()).ToList(); if (rows.Count == 0) return; rows.Last().Toggle(); await Task.Delay(300); Shot(dir, "limpar-3-itens"); sv.ScrollToEnd(); await Task.Delay(300); Shot(dir, "limpar-4-itens"); rows.Last().Toggle();
            mainBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await Task.Delay(400); sv.ScrollToEnd(); await Task.Delay(300); Shot(dir, "limpar-5-confirmar");
        }
        /// <summary>Fotografa o resumo com números fictícios. Nada é limpo.</summary>
        public async Task Party(string dir)
        {
            Directory.CreateDirectory(dir); nav["Manutenção"].IsChecked = true; toolBtn["Liberar memória"].IsChecked = true; await Task.Delay(900); double G = 1L << 30;
            var disk = new Summary { Title = "Limpeza concluída", Label = "recuperados no disco", Gain = 38.4 * G, Total = 476 * G, FreeBefore = 41.2 * G, FreeAfter = 79.6 * G, Lines = { Tuple.Create("Arquivos de instalações anteriores do Windows", "17,9 GB"), Tuple.Create("Ferramentas de desenvolvimento", "11,2 GB"), Tuple.Create("Memória virtual e hibernação", "6,3 GB"), Tuple.Create("Caches e arquivos temporários", "2,1 GB"), Tuple.Create("Lixeira", "920,0 MB") }, Note = "Reinicie o computador para a memória virtual encolher." };
            var mem = new Summary { Title = "Memória liberada", Label = "devolvidos à memória", Gain = 3.2 * G, Total = 16 * G, FreeBefore = 4.1 * G, FreeAfter = 7.3 * G, Lines = { Tuple.Create("Programas que devolveram memória", "212") }, Note = "O alívio é temporário: os programas voltam a ocupar memória conforme o uso." };
            foreach (var s in new[] { Tuple.Create("disco", disk), Tuple.Create("memoria", mem) }) foreach (var t in new[] { .15, .5, 1.2, 2.5, 3.8, 5 }) { Celebrate(s.Item2, 1); party.Jump(t); await Task.Delay(120); party.Jump(t); Shot(dir, "festa-" + s.Item1 + "-" + (t * 10).ToString("00")); }
            Celebrate(new Summary { Title = "x", Label = "x" }, 1); await Task.Delay(150); Shot(dir, "festa-nada"); EndParty();
            // O caminho inteiro da tela, da confirmação ao resumo, com um item falso que não apaga nada.
            var t0 = Maintenance.Tools().First(x => x.Name == Maintenance.CleanName); t0.List = (l, c) => new List<Item> { new Item { Name = "Teste", Checked = true, Bytes = 64 << 20, Items = new List<Item> { new Item { Name = "Item falso", Checked = true, Bytes = 64 << 20, Tag = (Cleaner.Act)((l2, c2, step) => { step(64 << 20); return 64 << 20; }) } } } };
            Action<string> press = x => Buttons(this).First(b => b.IsEnabled && b.IsVisible && x.Equals(b.Content)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); ShowTool(t0); await lastScan(); await Task.Delay(300); press(t0.Button); await Task.Delay(300); Shot(dir, "real-1-confirmar"); press(t0.Button); await Task.Delay(1500); if (party == null) throw new InvalidOperationException("O resumo não apareceu."); Shot(dir, "real-2-resumo"); press("Concluir"); await Task.Delay(300); if (party != null) throw new InvalidOperationException("O resumo não fechou."); Shot(dir, "real-3-depois"); press("Voltar"); await Task.Delay(1500); Shot(dir, "real-4-voltar");
        }
        static IEnumerable<Button> Buttons(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is Button) yield return (Button)c; foreach (var b in Buttons(c)) yield return b; } }
        public async Task Automate(string dir, bool real, string json)
        {
            Directory.CreateDirectory(dir); Func<int, Task> wait = ms => Task.Delay(ms); await wait(700); Shot(dir, "1-inicio");
            if (real) { client.Text = "Teste automatizado"; var run = RunScan(); await wait(9000); Shot(dir, "2-durante"); await run; await wait(300); Shot(dir, "3-fim"); if (report != null) { App.SaveJson(report, Path.Combine(dir, "relatorio.json")); ReportHtml.Save(report, Path.Combine(dir, "relatorio.html")); if (report.PcapPath != null) File.Copy(report.PcapPath, Path.Combine(dir, "captura.pcap"), true); } else return; }
            else if (json != null)
            {
                report = App.LoadReport(json); Diagnosis.Build(report); report.Findings.Sort((x, y) => y.Severity.CompareTo(x.Severity)); RefreshReport(); var r = report; limited.Children.Clear(); F<TextBlock>("AdminText").Text = "Versão " + App.Version + "\nModo administrador"; client.Text = r.Client; tech.Text = r.Technician;
                string[] msg = { r.Machine.Os, NetInfo.TipoLongo(r.Link) + " · sinal " + r.Link.Rssi + " dBm", Util.Ms(r.Internet[0].Avg) + " · perda " + r.Internet[0].LossPct.ToString("0.0") + "%", "Resposta média " + Util.Ms(r.Dns[0].Avg), "↓ " + r.Speed.DownMbps.ToString("0") + "  ↑ " + r.Speed.UpMbps.ToString("0") + " Mbps", r.Services.Count(x => x.Status == "Conectado") + " de " + r.Services.Count + " serviços conectados", "NAT: " + r.Nat.Summary, r.Capture.Tcp.ToString("N0") + " pacotes TCP · " + r.Capture.RetransPct.ToString("0.00") + "% reenviados" };
                for (int i = 0; i < 8; i++) { disc.States[i] = StageState.Done; stageMsg[i].Text = msg[i]; stageMsg[i].Foreground = Pal.Tx; stageName[i].Foreground = Pal.Cy; } Finish(r); disc.InvalidateVisual(); await wait(300); Shot(dir, "3-fim");
            }
            foreach (var n in new[] { "Relatório", "Jogos e portas", "Computador" }) { nav[n].IsChecked = true; await wait(350); Shot(dir, "4-" + n); }
            nav["Relatório"].IsChecked = true; await wait(300); foreach (var on in new[] { true, false, true }) { advBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await wait(300); if (showAdvanced != on) throw new InvalidOperationException("O botão de detalhes técnicos não respondeu."); } var sv = page["Relatório"] as ScrollViewer; if (sv != null) { for (int i = 1; i < 5; i++) { sv.ScrollToVerticalOffset(i * 600); await wait(250); Shot(dir, "5-avancado-" + i); } }
            nav["Sobre"].IsChecked = true; for (int i = 0; i <= 50; i++) { scene.Jump(i * .1); UpdateLayout(); await wait(20); Shot(dir, "sobre-" + i.ToString("00")); }
            nav["Manutenção"].IsChecked = true; toolBtn["Limpeza de disco"].IsChecked = true; await wait(300); Shot(dir, "6-manutencao");
        }
        void Shot(string dir, string n) { UpdateLayout(); double k = 1; var b = new RenderTargetBitmap((int)(root.ActualWidth * k), (int)(root.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32); b.Render(root); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(dir, n + ".png"))) e.Save(f); }
    }
}
