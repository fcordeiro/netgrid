using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetGrid
{
    /// <summary>Painel das ferramentas de tráfego: situação, medidas em barras, botões e aviso de privacidade.</summary>
    public abstract class LensPanel : StackPanel, IToolView
    {
        protected readonly TextBlock Head, Sub, Said; protected readonly WrapPanel Top = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) }, Act = new WrapPanel(); protected readonly BarsView Bars; protected bool On; readonly Func<string, Action, Button> make; readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        static TextBlock T(Brush b, double size, string s = "") { return new TextBlock { Text = s, FontSize = size, Foreground = b, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) }; }
        protected LensPanel(Func<string, Action, Button> m, Func<List<Bar>> bars, string empty, string privacy, double max = 0)
        {
            make = m; Margin = new Thickness(0, 0, 0, 14); Children.Add(Head = T(Pal.Tx, 22)); Head.FontFamily = Pal.Disp; Children.Add(Sub = T(Pal.Mut, 13.5)); Children.Add(Top); Children.Add(Bars = new BarsView(bars, empty) { Max = max }); Children.Add(Act); Children.Add(Said = T(Pal.Cy, 13.5)); Children.Add(T(Pal.Mut, 13, privacy));
            timer.Tick += (s, e) => { Draw(); Bars.Reload(); }; Loaded += (s, e) => Reload(); Unloaded += (s, e) => timer.Stop();
        }
        public void Work(bool w) { On = w; if (w) { Said.Text = ""; timer.Start(); } else timer.Stop(); Bars.Work(w); Reload(); }
        public void Advance(double p) { }
        public void Reload() { if (On && IsLoaded) timer.Start(); Top.Children.Clear(); Act.Children.Clear(); Draw(); Buttons(); Bars.Reload(); }
        protected Button Add(Panel to, string s, Action a, bool chosen = false) { var b = make(s, a); b.Margin = new Thickness(0, 4, 10, 8); if (chosen) { b.Background = Pal.B(Pal.C("#16455A")); b.Foreground = Pal.Tx; System.Windows.Automation.AutomationProperties.SetItemStatus(b, "selecionado"); } to.Children.Add(b); return b; }
        protected void Try(Action a) { try { a(); } catch (Exception e) { Said.Text = "Não foi possível concluir: " + e.Message; } }
        protected static string Clock(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return (int)t.TotalMinutes + ":" + t.Seconds.ToString("00"); }
        protected abstract void Draw(); protected virtual void Buttons() { }
    }

    public class XRayPanel : LensPanel
    {
        List<string> apps; bool asking;
        public XRayPanel(Func<string, Action, Button> m) : base(m, XRay.Bars, "O tempo até cada servidor aparece aqui.", "Privacidade: a gravação fica neste computador, sem o conteúdo das páginas, e é apagada ao fechar o NetGrid. Para dizer de quem é cada servidor, só o endereço dele é consultado na base pública da Team Cymru.") { }
        protected override void Draw()
        {
            string n = XRay.Target ?? "todos os programas"; if (On) { Head.Text = XRay.Elapsed < 0 ? "Preparando…" : "Gravando há " + Clock(XRay.Elapsed); Sub.Text = XRay.Target == null ? "Use agora o programa que quer examinar." : "Use agora: " + n + ". Um minuto costuma bastar; para sozinho em 3."; return; }
            Head.Text = XRay.Last == null ? "Escolha o programa" : "Mostrando " + n; Sub.Text = XRay.Last == null ? "Selecionado: " + n + ". Se o jogo ainda não abriu, abra-o e atualize a lista, ou grave todos e escolha depois." : "Escolha outro programa para vê-lo na mesma gravação.";
        }
        protected override void Buttons()
        {
            if (On) return; var rec = XRay.Last; if (rec == null && apps == null) { if (!asking) { asking = true; System.Threading.Tasks.Task.Run(() => XRay.Running()).ContinueWith(t => { asking = false; apps = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : new List<string>(); Dispatcher.BeginInvoke(new Action(() => { if (!On) Reload(); })); }); } return; }
            var l = rec == null ? apps : rec.Servers.Where(v => v.Proc != "").GroupBy(v => v.Proc).OrderByDescending(g => g.Sum(v => v.Down + v.Up)).Select(g => g.Key).Take(14).ToList(); if (XRay.Target != null && !l.Contains(XRay.Target, StringComparer.OrdinalIgnoreCase)) l = new[] { XRay.Target }.Concat(l).ToList();
            Add(Top, "Todos", () => Set(null), XRay.Target == null); foreach (string a in l) { string n = a; Add(Top, n, () => Set(n), n.Equals(XRay.Target, StringComparison.OrdinalIgnoreCase)); }
            if (rec == null) { Add(Act, "Atualizar lista", () => { apps = null; Reload(); }); Add(Act, "Escolher pelo arquivo…", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programas|*.exe" }; if (d.ShowDialog() == true) Set(Path.GetFileNameWithoutExtension(d.FileName)); }); return; }
            if (rec.Pcap != null && File.Exists(rec.Pcap)) { var ips = rec.Servers.Where(v => XRay.Target == null || v.Proc.Equals(XRay.Target, StringComparison.OrdinalIgnoreCase)).Select(v => v.Ip).Distinct().Take(40).ToList(); string f = XRay.Target == null || ips.Count == 0 ? null : string.Join(" || ", ips.Select(i => (i.Contains(":") ? "ipv6" : "ip") + ".addr == " + i)); Add(Act, "Abrir no Wireshark", () => Try(() => Tshark.OpenGui(rec.Pcap, f))); }
            Add(Act, "Apagar gravação", () => { XRay.Clear(); apps = null; if (Maintenance.OnReset != null) Maintenance.OnReset(); });
        }
        void Set(string n) { XRay.Target = n; if (XRay.Last == null) { Reload(); return; } XRay.Refilter = true; if (Maintenance.OnDo != null && Maintenance.OnRefresh != null) { Maintenance.OnRefresh(); } }
    }

    public class CallPanel : LensPanel
    {
        public CallPanel(Func<string, Action, Button> m) : base(m, Calls.Bars, "Perda, variação e tempo de resposta aparecem aqui.", "Privacidade: voz e vídeo são criptografados e não podem ser ouvidos nem vistos. Só a numeração dos pacotes é lida, e a gravação é apagada assim que a análise termina.", 1) { }
        protected override void Draw() { if (On) { Head.Text = Calls.Elapsed < 0 ? "Analisando…" : "Gravando há " + Clock(Calls.Elapsed); Sub.Text = "Deixe a chamada ativa e peça para a outra pessoa falar. Para sozinha em 30 minutos."; } else { Head.Text = Calls.Last == null ? "Pronto para medir" : "Resultado de " + Recorder.Say(Calls.Last.Seconds) + " de gravação"; Sub.Text = Calls.Last == null ? "Funciona com programas que usam o padrão RTP, como Teams, Zoom, Discord, Meet e WhatsApp." : "As barras mostram o quanto cada medida se aproxima de atrapalhar a conversa."; } }
    }

    public class PlainPanel : LensPanel
    {
        public PlainPanel(Func<string, Action, Button> m) : base(m, Plain.Bars, "O que trafegar sem proteção aparece aqui.", "Privacidade: se uma senha passar aberta, o NetGrid avisa onde, mas não a mostra nem guarda. A gravação é apagada assim que a análise termina.") { }
        protected override void Draw() { if (On) { Head.Text = Plain.Elapsed < 0 ? "Analisando…" : "Observando há " + Clock(Plain.Elapsed); Sub.Text = "Use os programas e sites que quer conferir. Para sozinho em 10 minutos."; } else { Head.Text = Plain.Last == null ? "Pronto para observar" : "Resultado de " + Recorder.Say(Plain.Last.Seconds) + " de observação"; Sub.Text = "Só vê o que este computador usar enquanto observa."; } }
    }

    public class ForeignPanel : LensPanel
    {
        public ForeignPanel(Func<string, Action, Button> m) : base(m, Foreign.Bars, "O tempo de cada servidor aparece aqui.", "Use só capturas que você tem autorização para ver: elas mostram com quem o computador falou. A cópia usada na análise é apagada ao fechar o NetGrid; o arquivo original não é alterado.") { }
        protected override void Draw() { var o = Foreign.Last; if (On) { Head.Text = "Analisando…"; Sub.Text = "Arquivos grandes podem levar alguns minutos."; return; } Head.Text = o == null ? "Escolha a captura" : o.Name; Sub.Text = o == null ? "Aceita .pcap, .pcapng e .cap, do NetGrid, do Wireshark ou de outro programa." : "Computador analisado: " + o.Chosen + ". Se não for este, escolha outro abaixo."; }
        protected override void Buttons()
        {
            if (On) return; var o = Foreign.Last; Add(Act, o == null ? "Escolher arquivo…" : "Abrir outro arquivo…", () => { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Capturas|*.pcap;*.pcapng;*.cap;*.gz|Todos|*.*" }; if (d.ShowDialog() == true) { Foreign.Pick = d.FileName; Maintenance.OnRefresh(); } }); if (o == null) return;
            if (o.Hosts.Count > 1) foreach (var h in o.Hosts) { string ip = h.Ip; Add(Top, ip + "  " + h.Share.ToString("0") + "%", () => { Foreign.Choose = ip; Maintenance.OnRefresh(); }, ip == o.Chosen); }
            Add(Act, "Abrir relatório", () => Try(() => { string p = Path.Combine(ReportHtml.DefaultFolder, ReportHtml.FileName(o.Report)); ReportHtml.Save(o.Report, p); Said.Text = "Salvo em " + p; Util.Open(p); }));
            Add(Act, "Salvar em PDF…", () => Try(() => { var d = new Microsoft.Win32.SaveFileDialog { FileName = Path.ChangeExtension(ReportHtml.FileName(o.Report), ".pdf"), InitialDirectory = ReportHtml.DefaultFolder, Filter = "PDF|*.pdf|PDF completo, com os detalhes técnicos|*.pdf", FilterIndex = 2 }; if (d.ShowDialog() == true) { ReportPdf.Save(o.Report, d.FileName, d.FilterIndex == 2); Said.Text = "Salvo em " + d.FileName; Util.Open(d.FileName); } }));
            Add(Act, "Abrir no Wireshark", () => Try(() => Tshark.OpenGui(o.Pcap, null)));
        }
    }
}
