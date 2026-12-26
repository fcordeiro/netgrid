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
    /// <summary>Traçado da vigia: a linha ciano é o tempo de resposta, as faixas são as falhas.</summary>
    public class RecorderStrip : Animated
    {
        public Recorder.Session Data; public bool On;
        public RecorderStrip() { Height = 150; Margin = new Thickness(0, 6, 0, 10); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 760), h = 112; if (w < 300) return; var ui = new FontFamily("Segoe UI"); Action<string, double, double, TextAlignment> put = (s, x, y, al) => { var t = Pal.T(s, 12, Pal.Mut, ui, FontWeights.Normal, this); t.TextAlignment = al; d.DrawText(t, new Point(x, y)); };
            foreach (var q in new[] { 0, .5, 1 }) d.DrawLine(Pal.P(Pal.CLine, q == 1 ? 1 : .5, 1), new Point(0, 4 + h * q), new Point(w, 4 + h * q)); var l = Data == null ? null : Data.Samples; if (l == null || l.Count < 2) { put(On ? "Começando a vigia…" : "O traçado da conexão aparece aqui.", w / 2, h / 2 - 16, TextAlignment.Center); return; }
            double a = Data.Start, span = Math.Max(60, (On ? l[l.Count - 1].T : Data.End) - a); Func<double, double> X = t => w * Math.Max(0, Math.Min(1, (t - a) / span)), Y = ms => 4 + h - h * Math.Min(1, Math.Log10(1 + ms) / 3); // escala logarítmica: 1 s no topo
            foreach (var e in Data.Events) { var c = e.Kind == "lento" || e.Kind == "dns" ? Pal.CAmb : Pal.CRed; double x = X(e.Start), z = Math.Max(3, X(e.End) - x); double k = e.Open && On && Pal.Motion ? .6 + .4 * Math.Sin(Time * 4) : 1; d.DrawRectangle(Pal.B(Color.FromArgb((byte)(95 * k), c.R, c.G, c.B)), null, new Rect(x, 4, z, h)); d.DrawRectangle(Pal.B(c), null, new Rect(x, 4 + h - 3, z, 3)); }
            // um ponto por pixel, o pior de cada trecho: um pico de um segundo continua visível em horas de vigia
            var g = new StreamGeometry(); using (var o = g.Open()) { bool pen = false; int i = 0; for (int px = 0; px <= (int)w && i < l.Count; px++) { double end = a + span * (px + 1) / w; int worst = -1; bool any = false, lost = false; for (; i < l.Count && l[i].T <= end; i++) { any = true; if (l[i].Net < 0) lost = true; else worst = Math.Max(worst, l[i].Net); } if (!any) continue; if (lost || worst < 0) { pen = false; continue; } var p = new Point(px, Y(worst)); if (pen) o.LineTo(p, true, false); else o.BeginFigure(p, false, false); pen = true; } }
            g.Freeze(); d.DrawGeometry(null, Pal.P(Pal.CCy, .2, 6), g); d.DrawGeometry(null, Pal.P(Pal.CCy, 1, 1.6), g); if (On && l[l.Count - 1].Net >= 0) { double r = Pal.Motion ? 3 + Math.Sin(Time * 5) : 3; d.DrawEllipse(Pal.Amb, null, new Point(X(l[l.Count - 1].T), Y(l[l.Count - 1].Net)), r, r); }
            string f = span > 86000 ? "dd/MM HH:mm" : span < 600 ? "HH:mm:ss" : "HH:mm"; put(Recorder.Clock(a).ToString(f), 0, h + 10, TextAlignment.Left); put(Recorder.Clock(a + span / 2).ToString(f), w / 2, h + 10, TextAlignment.Center); put(Recorder.Clock(a + span).ToString(f), w, h + 10, TextAlignment.Right);
        }
    }

    public class RecorderPanel : StackPanel, IToolView
    {
        readonly RecorderStrip strip = new RecorderStrip(); readonly TextBlock head, sub, said; readonly WrapPanel act = new WrapPanel(); readonly Func<string, Action, Button> btn; readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; bool on;
        static TextBlock T(string s, Brush b, double size) { return new TextBlock { Text = s, FontSize = size, Foreground = b, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) }; }
        public RecorderPanel(Func<string, Action, Button> make)
        {
            btn = make; Margin = new Thickness(0, 0, 0, 14); Children.Add(head = T("", Pal.Tx, 22)); head.FontFamily = Pal.Disp; Children.Add(sub = T("", Pal.Mut, 13.5)); Children.Add(strip); Children.Add(act); Children.Add(said = T("", Pal.Cy, 13.5));
            Children.Add(T("Privacidade: a gravação fica só neste computador. Ela registra com quais endereços e sites o computador falou, nunca o conteúdo. Só os 2 minutos em volta de cada falha são guardados, e tudo é apagado ao fechar o NetGrid, menos o que você salvar.", Pal.Mut, 13)); timer.Tick += (s, e) => Draw(); Loaded += (s, e) => Reload(); Unloaded += (s, e) => timer.Stop();
        }
        public void Work(bool w) { on = strip.On = w; if (w) { said.Text = ""; timer.Start(); } else timer.Stop(); Reload(); }
        public void Advance(double p) { }
        public void Reload() { if (on && IsLoaded) timer.Start(); Draw(); act.Children.Clear(); var s = Recorder.Last; if (on || s == null) return; Action<string, Action> add = (n, f) => { var b = btn(n, f); b.Margin = new Thickness(0, 4, 10, 8); act.Children.Add(b); };
            add("Salvar resultado", () => Try(() => { string p = Path.Combine(ReportHtml.DefaultFolder, Recorder.FileName(s) + ".html"); Recorder.Save(s, p); said.Text = "Salvo em " + p; Util.Open(p); }));
            if (s.Pcap != null) { add("Abrir no Wireshark", () => Try(() => Tshark.OpenGui(s.Pcap, null))); add("Salvar captura…", () => Try(() => { var d = new Microsoft.Win32.SaveFileDialog { FileName = Recorder.FileName(s) + ".pcap", Filter = "Captura|*.pcap" }; if (d.ShowDialog() == true) { File.Copy(s.Pcap, d.FileName, true); said.Text = "Captura salva. Ela mostra os sites acessados perto das falhas: envie só a quem você confia."; } })); }
            add("Apagar gravação", () => { Recorder.Clear(); Reload(); said.Text = "A gravação foi apagada."; if (Maintenance.OnReset != null) Maintenance.OnReset(); }); }
        void Try(Action a) { try { a(); } catch (Exception e) { said.Text = "Não foi possível concluir: " + e.Message; } }
        void Draw()
        {
            var s = strip.Data = Recorder.Snapshot(); strip.InvalidateVisual(); if (s == null) { head.Text = on ? "Preparando a vigia…" : "Pronto para vigiar"; sub.Text = "Deixe gravando enquanto a internet cai e volta. O computador não entra em suspensão durante a vigia, que para sozinha em 24 horas."; return; }
            head.Text = Recorder.Headline(s); var x = s.Samples.LastOrDefault(); sub.Text = !on || x == null ? Recorder.Clock(s.Start).ToString("dd/MM HH:mm") + " a " + Recorder.Clock(s.End).ToString("dd/MM HH:mm") : x.Net < 0 ? "Agora: sem internet" + (x.Link ? "" : ", placa desconectada") : "Agora: internet em " + Util.Ms(x.Net) + (x.Gw >= 0 ? ", roteador em " + Util.Ms(x.Gw) : "") + (x.Dns >= 0 ? ", DNS em " + Util.Ms(x.Dns) : "");
            System.Windows.Automation.AutomationProperties.SetName(strip, head.Text);
        }
    }
}
