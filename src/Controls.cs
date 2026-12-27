using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NetGrid
{
    public static class Pal
    {
        public static readonly Color CCy = C("#8DEBFF"), CAmb = C("#FFA63D"), CRed = C("#FF6A4D"), CInfo = C("#C4DBE4"), CLine = C("#16455A"), CMut = C("#8FB3C1"), CTx = C("#E3F6FB");
        public static readonly Brush Cy = B(CCy), Amb = B(CAmb), Red = B(CRed), Info = B(CInfo), Line = B(CLine), Mut = B(CMut), Tx = B(CTx), Panel = B(C("#D906131B"));
        public static readonly FontFamily Disp = new FontFamily("Bahnschrift, Segoe UI"), Mono = new FontFamily("Cascadia Mono, Consolas");
        public static Color C(string s) { return (Color)ColorConverter.ConvertFromString(s); }
        public static Brush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        public static Brush Sv(Sev s) { return s == Sev.Crit ? Red : s == Sev.Warn ? Amb : s == Sev.Info ? Info : Cy; }
        public static Color SvC(Sev s) { return s == Sev.Crit ? CRed : s == Sev.Warn ? CAmb : s == Sev.Info ? CInfo : CCy; }
        public static Pen P(Color c, double a, double w) { var p = new Pen(B(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)), w) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }; p.Freeze(); return p; }
        public static bool Motion { get { return SystemParameters.ClientAreaAnimation && (RenderCapability.Tier >> 16) > 0; } }
        public static FormattedText T(string s, double size, Brush b, FontFamily f, FontWeight w, Visual v, double max = 0) { var t = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(f, FontStyles.Normal, w, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip) { TextAlignment = TextAlignment.Center }; if (max > 0) t.MaxTextWidth = max; return t; }
    }

    public abstract class Animated : FrameworkElement
    {
        readonly Stopwatch clock = Stopwatch.StartNew(); double last; bool hooked; protected double Time, Rate = 30; // Rate = quadros por segundo
        public bool Active = true;
        protected Animated() { IsHitTestVisible = false; IsVisibleChanged += (s, e) => Hook(); Loaded += (s, e) => Hook(); Unloaded += (s, e) => { if (hooked) { CompositionTarget.Rendering -= Tick; hooked = false; } }; }
        void Hook() { bool on = IsVisible && Pal.Motion; if (on == hooked) return; if (on) CompositionTarget.Rendering += Tick; else CompositionTarget.Rendering -= Tick; hooked = on; }
        void Tick(object s, EventArgs e) { double t = clock.Elapsed.TotalSeconds; if (t - last < 1 / Rate) return; double dt = Math.Min(0.1, t - last); last = t; if (!Active) return; Time += dt; Step(dt); InvalidateVisual(); }
        protected virtual void Step(double dt) { }
    }

    /// <summary>Disco de identidade: oito segmentos, um por teste. A cor é o resultado do teste.</summary>
    public class Disc : Animated
    {
        public StageState[] States = new StageState[8]; public Color?[] Tint = new Color?[8]; public string Big = "Pronto", Small = ""; public Color Core = Pal.CCy; public bool Busy;
        protected override void OnRender(DrawingContext d)
        {
            double r = Math.Min(ActualWidth, ActualHeight) / 2 - 16; if (r < 40) return; var c = new Point(ActualWidth / 2, ActualHeight / 2);
            var body = new RadialGradientBrush(Color.FromArgb(235, 2, 9, 14), Color.FromArgb(240, 9, 26, 36)); d.DrawEllipse(body, Pal.P(Pal.CLine, 1, 1), c, r, r);
            double seg = r * 0.86, gap = 5;
            for (int i = 0; i < 8; i++)
            {
                double a0 = -90 + i * 45 + gap / 2, a1 = a0 + 45 - gap; var st = States[i]; var col = Tint[i] ?? Pal.CCy; var g = Arc(c, seg, a0, a1);
                if (st == StageState.Waiting) { d.DrawGeometry(null, Pal.P(Pal.CLine, .9, 5), g); continue; }
                if (st == StageState.Skipped) { d.DrawGeometry(null, Pal.P(Pal.CMut, .45, 5), g); continue; }
                double k = st == StageState.Running ? .55 + .45 * Math.Sin(Time * 6) : 1; if (!Pal.Motion) k = 1;
                d.DrawGeometry(null, Pal.P(col, .07 * k, 26), g); d.DrawGeometry(null, Pal.P(col, .16 * k, 15), g); d.DrawGeometry(null, Pal.P(col, .35 + .65 * k, 6), g); d.DrawGeometry(null, Pal.P(Colors.White, .55 * k, 1.6), g);
            }
            double rot = Busy ? Time * 24 : 0; // as ranhuras só giram enquanto há teste rodando
            for (int i = 0; i < 72; i++) { double a = (i * 5 + rot) * Math.PI / 180, r0 = r * .73, r1 = r * (i % 9 == 0 ? .67 : .705); d.DrawLine(Pal.P(Core, i % 9 == 0 ? .75 : .28, 1), new Point(c.X + r0 * Math.Cos(a), c.Y + r0 * Math.Sin(a)), new Point(c.X + r1 * Math.Cos(a), c.Y + r1 * Math.Sin(a))); }
            double ri = r * .6; d.DrawEllipse(null, Pal.P(Core, .06, 26), c, ri, ri); d.DrawEllipse(null, Pal.P(Core, .14, 13), c, ri, ri); d.DrawEllipse(null, Pal.P(Core, 1, 3.5), c, ri, ri); d.DrawEllipse(null, Pal.P(Colors.White, .7, 1.2), c, ri, ri);
            var t = Pal.T(Big, r * (Big.Length > 5 ? .19 : .3), Pal.Tx, Pal.Disp, FontWeights.Light, this); var s = Pal.T(Small, Math.Max(13, r * .075), Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this, ri * 1.5);
            double h = t.Height + (Small == "" ? 0 : s.Height + 2), y = c.Y - h / 2; d.DrawText(t, new Point(c.X, y)); if (Small != "") d.DrawText(s, new Point(c.X - ri * .75, y + t.Height + 2));
        }
        internal static Geometry Arc(Point c, double r, double a0, double a1) { Func<double, Point> p = a => new Point(c.X + r * Math.Cos(a * Math.PI / 180), c.Y + r * Math.Sin(a * Math.PI / 180)); var g = new StreamGeometry(); using (var x = g.Open()) { x.BeginFigure(p(a0), false, false); x.ArcTo(p(a1), new Size(r, r), 0, a1 - a0 > 180, SweepDirection.Clockwise, true, false); } g.Freeze(); return g; }
    }

    /// <summary>A Grade em perspectiva, com duas light cycles deixando rastro. Congela durante a medição para não consumir CPU.</summary>
    public class GridFloor : Animated
    {
        class Cycle { public Color Col; public List<Point> Pts = new List<Point>(); public Vector Dir; public double ToTurn; }
        readonly Random rnd = new Random(7); readonly List<Cycle> cycles = new List<Cycle>();
        public GridFloor()
        {
            cycles.Add(new Cycle { Col = Pal.CCy, Dir = new Vector(1, 0), ToTurn = 3, Pts = { new Point(-6, 5), new Point(-6, 5) } }); cycles.Add(new Cycle { Col = Pal.CAmb, Dir = new Vector(-1, 0), ToTurn = 4, Pts = { new Point(7, 8), new Point(7, 8) } });
            for (int i = 0; i < 160; i++) Step(.05);
        }
        protected override void Step(double dt)
        {
            foreach (var c in cycles)
            {
                double go = dt * 3.2;
                while (go > 0)
                {
                    double m = Math.Min(go, c.ToTurn); c.Pts[c.Pts.Count - 1] += c.Dir * m; go -= m; c.ToTurn -= m; if (c.ToTurn > 1e-6) continue;
                    var p = c.Pts[c.Pts.Count - 1]; p = new Point(Math.Round(p.X), Math.Round(p.Y)); c.Pts[c.Pts.Count - 1] = p; bool h = c.Dir.X != 0; double s = rnd.Next(2) * 2 - 1;
                    if (h) { if (p.Y <= 4) s = 1; if (p.Y >= 11) s = -1; c.Dir = new Vector(0, s); c.ToTurn = s > 0 ? rnd.Next(1, Math.Max(2, 13 - (int)p.Y)) : rnd.Next(1, Math.Max(2, (int)p.Y - 2)); } else { if (p.X > 5) s = -1; if (p.X < -5) s = 1; c.Dir = new Vector(s, 0); c.ToTurn = rnd.Next(2, 7); }
                    c.Pts.Add(p); if (c.Pts.Count > 7) c.Pts.RemoveAt(0);
                }
            }
        }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight, cx = w * .5; if (w < 10 || h < 10) return; double f = w * .42;
            Func<double, double, double, Point> P = (x, y, z) => new Point(cx + x * f / z, (h * 2.6 - y * h * 2.6) / z);
            d.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            var glow = new LinearGradientBrush(Color.FromArgb(60, 141, 235, 255), Color.FromArgb(0, 141, 235, 255), 90); d.DrawRectangle(glow, null, new Rect(0, 0, w, h * .22)); d.DrawLine(Pal.P(Pal.CCy, .55, 1), new Point(0, .5), new Point(w, .5));
            for (int i = -40; i <= 40; i++) d.DrawLine(Pal.P(Pal.CLine, .75, 1), P(i, 0, 40), P(i, 0, 1.6)); for (int z = 2; z < 30; z++) { double y = P(0, 0, z).Y; d.DrawLine(Pal.P(Pal.CLine, Math.Min(.85, 5.0 / z), 1), new Point(0, y), new Point(w, y)); }
            foreach (var c in cycles)
            {
                for (int i = 1; i < c.Pts.Count; i++)
                {
                    Point a = c.Pts[i - 1], b = c.Pts[i]; double al = (double)i / c.Pts.Count; const double H = .16; var g = new StreamGeometry(); using (var x = g.Open()) { x.BeginFigure(P(a.X, 0, a.Y), true, true); x.LineTo(P(b.X, 0, b.Y), true, false); x.LineTo(P(b.X, H, b.Y), true, false); x.LineTo(P(a.X, H, a.Y), true, false); }
                    g.Freeze(); d.DrawGeometry(Pal.B(Color.FromArgb((byte)(70 * al), c.Col.R, c.Col.G, c.Col.B)), null, g); d.DrawLine(Pal.P(c.Col, .9 * al, 1.6), P(a.X, H, a.Y), P(b.X, H, b.Y)); d.DrawLine(Pal.P(c.Col, .15 * al, 7), P(a.X, 0, a.Y), P(b.X, 0, b.Y));
                }
                var q = c.Pts[c.Pts.Count - 1]; double sc = 1 / q.Y; d.DrawEllipse(Pal.B(Color.FromArgb(50, c.Col.R, c.Col.G, c.Col.B)), null, P(q.X, .08, q.Y), 60 * sc, 34 * sc); d.DrawEllipse(Brushes.White, null, P(q.X, .08, q.Y), 13 * sc, 9 * sc);
            }
            d.Pop();
        }
    }

    /// <summary>Tempo de resposta ao longo do teste. Traço vertical = pacote perdido.</summary>
    public class Trace : FrameworkElement
    {
        readonly List<Tuple<Color, List<int>>> sets = new List<Tuple<Color, List<int>>>(); public Trace() { Height = 120; }
        public void Add(Color c, List<int> v) { if (v != null && v.Count > 0) sets.Add(Tuple.Create(c, v)); }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth - 46, h = ActualHeight - 6; if (w < 20 || sets.Count == 0) return; int total = sets.Sum(s => s.Item2.Count); double max = Math.Max(40, sets.SelectMany(s => s.Item2).Max() * 1.1), x = 46, st = w / total;
            for (int i = 0; i <= 2; i++) { double y = 3 + h * i / 2 * .97; d.DrawLine(Pal.P(Pal.CLine, .7, 1), new Point(46, y), new Point(46 + w, y)); var t = Pal.T((max * (2 - i) / 2).ToString("0") + (i == 0 ? " ms" : ""), 11, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this); t.TextAlignment = TextAlignment.Right; d.DrawText(t, new Point(40, y - (i == 2 ? 13 : 3))); }
            foreach (var s in sets) { var g = new StreamGeometry(); using (var q = g.Open()) { bool on = false; foreach (int v in s.Item2) { x += st; if (v < 0) { d.DrawLine(Pal.P(Pal.CRed, .9, Math.Max(1, st * .6)), new Point(x, 3), new Point(x, h)); on = false; continue; } var p = new Point(x, 3 + h * .97 * (1 - v / max)); if (!on) q.BeginFigure(p, false, false); else q.LineTo(p, true, true); on = true; } } g.Freeze(); d.DrawGeometry(null, Pal.P(s.Item1, .18, 6), g); d.DrawGeometry(null, Pal.P(s.Item1, 1, 1.6), g); }
        }
    }

    /// <summary>Caminho do computador até os serviços; cada trecho acende conforme o que foi encontrado nele.</summary>
    public class PathView : FrameworkElement
    {
        public Report R; public PathView() { Height = 92; }
        protected override void OnRender(DrawingContext d)
        {
            if (R == null) return; int n = Technical.Path.Length; double cell = ActualWidth / n, y = 22; var st = Technical.Path.Select(p => Diagnosis.HopState(R, p.Item1)).ToArray();
            for (int i = 1; i < n; i++) { var c = Pal.SvC(st[i]); Point a = new Point(cell * (i - .5) + 12, y), b = new Point(cell * (i + .5) - 12, y); d.DrawLine(Pal.P(c, .12, 12), a, b); d.DrawLine(Pal.P(c, 1, st[i] >= Sev.Warn ? 3 : 1.6), a, b); }
            for (int i = 0; i < n; i++)
            {
                var c = Pal.SvC(st[i]); var p = new Point(cell * (i + .5), y); d.DrawEllipse(null, Pal.P(c, .15, 12), p, 11, 11); d.DrawEllipse(Pal.B(Pal.C("#02070B")), Pal.P(c, 1, 3), p, 11, 11); if (st[i] >= Sev.Warn) d.DrawEllipse(Pal.B(c), null, p, 4.5, 4.5);
                d.DrawText(Pal.T(Technical.HopName(R, Technical.Path[i].Item1), 15, Pal.Tx, Pal.Disp, FontWeights.Normal, this), new Point(p.X, 44)); d.DrawText(Pal.T(Technical.HopText(st[i]), 13, Pal.Sv(st[i]), new FontFamily("Segoe UI"), FontWeights.Normal, this), new Point(p.X, 65));
            }
        }
    }
}
