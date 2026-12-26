using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetGrid
{
    public class Bar { public string Name, Note, Text, Sub; public double Value; public Sev Sev; public bool Live; } // Live = ainda sendo medido

    /// <summary>Barras de luz de uso geral. A escala é o maior valor, ou Max quando ele é conhecido.</summary>
    public class BarsView : Animated, IToolView
    {
        const double Row = 40; readonly Func<List<Bar>> query; readonly string empty; readonly DispatcherTimer timer; readonly Dictionary<string, double> len = new Dictionary<string, double>(); List<Bar> bars = new List<Bar>(); bool on, asking; public double Max;
        public BarsView(Func<List<Bar>> q, string none, double every = 0) { query = q; empty = none; Margin = new Thickness(0, 0, 0, 14); Height = 44; Loaded += (s, e) => { Reload(); if (timer != null) timer.Start(); }; if (every > 0) { timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(every) }; timer.Tick += (s, e) => { if (IsVisible) Reload(); }; Unloaded += (s, e) => timer.Stop(); } }
        public void Work(bool w) { on = w; Reload(); } public void Advance(double p) { Reload(); }
        public async void Reload()
        {
            if (asking) return; asking = true; try { bars = (await Task.Run(query) ?? new List<Bar>()).ToList(); } catch { } finally { asking = false; }
            Height = Math.Max(44, bars.Count * Row + 4); System.Windows.Automation.AutomationProperties.SetName(this, bars.Count == 0 ? empty : string.Join("; ", bars.Select(b => b.Name + " " + b.Text + " " + b.Sub))); InvalidateVisual();
        }
        double Top { get { return Math.Max(1e-9, Max > 0 ? Max : bars.Select(b => b.Value).DefaultIfEmpty(1).Max()); } }
        protected override void Step(double dt) { double t = Top, k = 1 - Math.Exp(-dt * 6); foreach (var b in bars) { double v; len.TryGetValue(b.Name, out v); len[b.Name] = v + (Math.Min(1, Math.Max(0, b.Value) / t) - v) * k; } }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 760), side = 190, x0 = 212, x1 = w - side - 8, y = 0, top = Top; if (w < 300) return; var ui = new FontFamily("Segoe UI"); if (x1 - x0 < 40) x1 = x0 + 40;
            Action<string, double, Brush, FontFamily, double, double, double, bool> put = (s, size, b, f, x, yy, mw, right) => { if (string.IsNullOrEmpty(s)) return; var t = Pal.T(s, size, b, f, FontWeights.Normal, this, mw); t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; t.TextAlignment = right ? TextAlignment.Right : TextAlignment.Left; d.DrawText(t, new Point(right ? x - mw : x, yy)); };
            if (bars.Count == 0) { put(on ? "Medindo…" : empty, 14.5, Pal.Mut, ui, 0, 10, w, false); if (on && Pal.Motion) { double q = Time * .6 % 1; d.DrawLine(Pal.P(Pal.CLine, 1, 1), new Point(0, 38), new Point(w, 38)); d.DrawRectangle(Pal.Amb, null, new Rect(w * q, 36.5, 12, 3)); } return; }
            foreach (var b in bars)
            {
                var c = b.Sev >= Sev.Warn ? Pal.SvC(b.Sev) : b.Sev == Sev.Info ? Pal.CInfo : Pal.CCy; double m = y + 17, v; if (!Pal.Motion || !len.TryGetValue(b.Name, out v)) v = Math.Min(1, Math.Max(0, b.Value) / top); double x = x0 + (x1 - x0) * v;
                put(b.Name, 14.5, Pal.Tx, Pal.Disp, 0, y, x0 - 14, false); put(b.Note, 12, Pal.Mut, ui, 0, y + 18, x0 - 14, false); d.DrawLine(Pal.P(Pal.CLine, .7, 1), new Point(x0, m), new Point(x1, m));
                if (v > .004) { d.DrawLine(Pal.P(c, .18, 13), new Point(x0, m), new Point(x, m)); d.DrawLine(Pal.P(c, .95, 4), new Point(x0, m), new Point(x, m)); d.DrawRectangle(Pal.Tx, null, new Rect(x - 2, m - 5, 3, 10)); }
                if (b.Live && Pal.Motion) { double q = (Time * .9 + y * .013) % 1; d.DrawRectangle(Pal.Amb, null, new Rect(x0 + (x1 - x0) * q - 4, m - 1.5, 8, 3)); } put(b.Text, 15, b.Sev >= Sev.Warn ? Pal.Sv(b.Sev) : Pal.Tx, Pal.Disp, w, y, side, true); put(b.Sub, 12, Pal.Mut, ui, w, y + 18, side, true); y += Row;
            }
        }
    }

    public class Mark { public DateTime When; public Sev Sev; public bool Change; public string Text; }

    /// <summary>Duas faixas de tempo: em cima o que mudou no computador, embaixo o que deu errado.</summary>
    public class EventsView : Animated, IToolView
    {
        readonly Func<List<Mark>> query; readonly int days; readonly bool single; List<Mark> marks = new List<Mark>(); bool on;
        public EventsView(Func<List<Mark>> q, int span, bool only = false) { query = q; days = span; single = only; Height = only ? 100 : 150; Margin = new Thickness(0, 0, 0, 14); }
        public void Work(bool w) { on = w; Reload(); } public void Advance(double p) { } public void Reload() { marks = query().ToList(); System.Windows.Automation.AutomationProperties.SetName(this, marks.Count(m => !m.Change) + " problemas e " + marks.Count(m => m.Change) + " mudanças em " + days + " dias"); InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 760), x0 = 84, x1 = w - 12, a = 38, b = single ? 38 : 88; if (w < 300) return; var ui = new FontFamily("Segoe UI"); var t0 = DateTime.Now.AddDays(-days); Func<DateTime, double> X = t => x0 + (x1 - x0) * Math.Max(0, Math.Min(1, (t - t0).TotalDays / days));
            Action<string, double, double, Brush, TextAlignment> put = (s, x, y, br, al) => { var t = Pal.T(s, 12.5, br, ui, FontWeights.Normal, this); t.TextAlignment = al; d.DrawText(t, new Point(x, y)); }; if (!single) put("Mudanças", 0, a - 9, Pal.Cy, TextAlignment.Left); put("Problemas", 0, b - 9, Pal.Amb, TextAlignment.Left);
            foreach (var y in new[] { a, b }) d.DrawLine(Pal.P(Pal.CLine, 1, 1.5), new Point(x0, y), new Point(x1, y)); for (int i = 0; i <= 4; i++) { var t = t0.AddDays(days * i / 4.0); d.DrawLine(Pal.P(Pal.CLine, .5, 1), new Point(X(t), a - 18), new Point(X(t), b + 18)); put(i == 4 ? "Hoje" : t.ToString("dd/MM"), X(t), b + 24, Pal.Mut, i == 4 ? TextAlignment.Right : i == 0 ? TextAlignment.Left : TextAlignment.Center); }
            foreach (var g in marks.GroupBy(m => Tuple.Create(m.Change, m.When.Date))) { var sv = g.Max(m => m.Sev); var c = g.Key.Item1 ? Pal.CCy : Pal.SvC(sv < Sev.Warn ? Sev.Warn : sv); double r = Math.Min(11, 3.5 + Math.Sqrt(g.Count()) * 1.6), pu = Pal.Motion && sv == Sev.Crit ? .6 + .4 * Math.Sin(Time * 3) : 1; var p = new Point(X(g.Key.Item2.AddHours(12)), g.Key.Item1 ? a : b); d.DrawEllipse(Pal.B(Color.FromArgb((byte)(60 * pu), c.R, c.G, c.B)), null, p, r + 6, r + 6); d.DrawEllipse(Pal.B(c), null, p, r, r); }
            if (on && Pal.Motion) { double x = x0 + (x1 - x0) * (Time * .5 % 1); d.DrawLine(Pal.P(Pal.CCy, .8, 1.5), new Point(x, a - 18), new Point(x, b + 18)); } else if (marks.Count == 0) put("Clique em Analisar para montar o histórico.", (x0 + x1) / 2, single ? 8 : 54, Pal.Mut, TextAlignment.Center);
        }
    }

    public class LanDevice { public string Ip, Mac, Name, Vendor, Kind; public bool Me, Router, Known, Random; public double Ms; }

    /// <summary>Rede local vista de cima: o roteador no centro e os aparelhos em volta. Âmbar = ainda não reconhecido.</summary>
    public class LanView : Animated, IToolView
    {
        readonly Func<List<LanDevice>> query; List<LanDevice> all = new List<LanDevice>(); bool on; public LanView(Func<List<LanDevice>> q) { query = q; Height = 270; Margin = new Thickness(0, 0, 0, 14); Loaded += (s, e) => Reload(); }
        public void Work(bool w) { on = w; Reload(); } public void Advance(double p) { Reload(); } public void Reload() { all = query().ToList(); System.Windows.Automation.AutomationProperties.SetName(this, all.Count + " aparelhos na rede"); InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 760), cy = ActualHeight / 2; if (w < 300) return; var c = new Point(w * .36, cy); var ui = new FontFamily("Segoe UI"); var l = all.Where(x => !x.Router).ToList(); double rx = w * .3, ry = cy - 30;
            foreach (var k in new[] { 1.0, .62 }) d.DrawEllipse(null, Pal.P(Pal.CLine, .7, 1), c, rx * k, ry * k); if (on && Pal.Motion) { double q = Time * .5 % 1; d.DrawEllipse(null, Pal.P(Pal.CCy, .8 * (1 - q), 2), c, rx * q * 1.1, ry * q * 1.1); }
            bool first = !Lan.Devices.Any(x => x.Known); // na primeira busca nada é novo
            for (int i = 0; i < l.Count && i < 60; i++) { double a = 2 * Math.PI * i / Math.Min(60, l.Count) - Math.PI / 2, k = l.Count > 12 && i % 2 == 1 ? .62 : 1; var p = new Point(c.X + rx * k * Math.Cos(a), c.Y + ry * k * Math.Sin(a)); var col = l[i].Me ? Pal.CTx : l[i].Known || first ? Pal.CCy : Pal.CAmb; d.DrawLine(Pal.P(col, .28, 1), c, p); if (Pal.Motion) { double q = (Time * .35 + i * .17) % 1; d.DrawRectangle(Pal.B(col), null, new Rect(c.X + (p.X - c.X) * q - 2, c.Y + (p.Y - c.Y) * q - 2, 4, 4)); } d.DrawEllipse(null, Pal.P(col, .2, 8), p, 7, 7); d.DrawEllipse(Pal.B(col), null, p, 5, 5); if (l.Count <= 14) { var t = Pal.T(l[i].Me ? "este PC" : "." + l[i].Ip.Split('.').Last(), 11.5, Pal.Mut, ui, FontWeights.Normal, this); d.DrawText(t, new Point(p.X, p.Y + (Math.Sin(a) < -.2 ? -24 : 9))); } }
            d.DrawEllipse(null, Pal.P(Pal.CCy, .15, 14), c, 17, 17); d.DrawEllipse(Pal.B(Pal.C("#02070B")), Pal.P(Pal.CCy, 1, 3), c, 17, 17); d.DrawEllipse(Pal.Cy, null, c, 5, 5); double lx = c.X + rx + 42; if (w - lx < 110) return; int nu = all.Count(x => !x.Known && !x.Me && !x.Router); Action<string, double, Brush, FontFamily, double> put = (s, size, b, f, y) => { var t = Pal.T(s, size, b, f, FontWeights.Light, this, w - lx); t.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(lx, y)); };
            put(all.Count == 0 ? (on ? "…" : "–") : all.Count.ToString(), 52, Pal.Tx, Pal.Disp, cy - 58); put(all.Count == 1 ? "aparelho na rede" : "aparelhos na rede", 14, Pal.Mut, ui, cy + 8); if (nu > 0 && !first) put(nu + (nu == 1 ? " não reconhecido" : " não reconhecidos"), 14, Pal.Amb, ui, cy + 30);
        }
    }
}
