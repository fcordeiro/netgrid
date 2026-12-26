using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NetGrid
{
    public class Slice { public string Name; public double Value; public Color? Tint; public string Note; }

    /// <summary>Visual de uma ferramenta: acompanha o andamento e se atualiza no fim.</summary>
    public interface IToolView { void Work(bool on); void Advance(double pct); void Reload(); }

    /// <summary>Rosca com legenda. As fatias deslizam até o novo valor sempre que os dados mudam.</summary>
    public class Donut : Animated
    {
        static readonly Color[] Wheel = { Pal.CCy, Pal.CAmb, Pal.C("#3F9BC4"), Pal.CTx, Pal.C("#2BC4A4"), Pal.C("#FFD98A"), Pal.C("#7C8CFF"), Pal.C("#C9784A"), Pal.C("#B7F0D0"), Pal.C("#9A7FD1"), Pal.C("#E86A92"), Pal.C("#A0C34E") };
        public static readonly Color Free = Pal.C("#1B4F66");
        List<Slice> data = new List<Slice>(); double[] shown = new double[0]; string big = "", small = ""; public Func<double, string> Format = v => Util.Bytes(v); public bool Busy;
        public Donut() { Height = 236; Margin = new Thickness(0, 0, 0, 14); }
        public void Set(IEnumerable<Slice> s, string b, string sm)
        {
            var old = new Dictionary<string, double>(); double t0 = Math.Max(1e-9, shown.Sum()); for (int i = 0; i < data.Count; i++) old[data[i].Name] = shown[i] / t0;
            data = s.Where(x => x.Value > 0).ToList(); double min = data.Sum(x => x.Value) / 2000; data.RemoveAll(x => x.Value < min); double t = Math.Max(1e-9, data.Sum(x => x.Value)); int w = 0; foreach (var x in data) if (x.Tint == null) x.Tint = Wheel[w++ % Wheel.Length];
            shown = data.Select(x => { double o; return Pal.Motion ? (old.TryGetValue(x.Name, out o) ? o * t : 0) : x.Value; }).ToArray(); big = b; small = sm;
            System.Windows.Automation.AutomationProperties.SetName(this, b + " " + sm + ": " + string.Join(", ", data.Select(x => x.Name + " " + Format(x.Value)))); InvalidateVisual();
        }
        protected override void Step(double dt) { double k = 1 - Math.Exp(-dt * 6); for (int i = 0; i < shown.Length; i++) shown[i] += (data[i].Value - shown[i]) * k; }
        protected override void OnRender(DrawingContext d)
        {
            double h = ActualHeight, r = h / 2 - 14; if (ActualWidth < 200) return; var c = new Point(r + 16, h / 2); double rm = r * .84, th = r * .24;
            d.DrawEllipse(null, Pal.P(Pal.CLine, .5, th), c, rm, rm); d.DrawEllipse(null, Pal.P(Pal.CCy, .35, 1), c, r + 6, r + 6);
            double total = data.Sum(x => x.Value), a = -90; if (total > 0) for (int i = 0; i < data.Count; i++) { double sw = 360 * shown[i] / total, gap = Math.Min(1.4, sw * .3); if (sw > .15) { var g = Disc.Arc(c, rm, a + gap / 2, a + Math.Min(359.9, sw) - gap / 2); var col = data[i].Tint.Value; if (col != Free) d.DrawGeometry(null, Pal.P(col, .13, th + 11), g); d.DrawGeometry(null, Pal.P(col, col == Free ? .8 : .92, th), g); } a += sw; }
            if (Busy) { double q = Time * 140; d.DrawGeometry(null, Pal.P(Colors.White, .8, 2), Disc.Arc(c, r + 6, q, q + 50)); d.DrawGeometry(null, Pal.P(Pal.CAmb, .8, 2), Disc.Arc(c, r + 6, q + 180, q + 230)); }
            var t = Pal.T(big, r * (big.Length > 7 ? .27 : .34), Pal.Tx, Pal.Disp, FontWeights.Light, this); var s = Pal.T(small, 12.5, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this, r * 1.2); double y = c.Y - (t.Height + s.Height) / 2; d.DrawText(t, new Point(c.X, y)); d.DrawText(s, new Point(c.X - r * .6, y + t.Height));
            double lx = c.X + r + 34, lw = ActualWidth - lx, row = Math.Min(24, (h - 8) / Math.Max(1, data.Count)); double ly = (h - row * data.Count) / 2; if (lw < 120) return;
            for (int i = 0; i < data.Count; i++)
            {
                double yy = ly + i * row; var col = data[i].Tint.Value; d.DrawRectangle(Pal.B(col), null, new Rect(lx, yy + row / 2 - 5, 10, 10)); var v = Pal.T(Format(data[i].Value), 13.5, Pal.Tx, new FontFamily("Segoe UI"), FontWeights.Normal, this); v.TextAlignment = TextAlignment.Right; d.DrawText(v, new Point(lx + Math.Min(lw, 390), yy + row / 2 - v.Height / 2));
                var n = Pal.T(data[i].Name + (data[i].Note == null ? "" : "  " + data[i].Note), 13.5, col == Free ? Pal.Mut : Pal.Tx, new FontFamily("Segoe UI"), FontWeights.Normal, this, Math.Max(40, Math.Min(lw, 390) - 110)); n.TextAlignment = TextAlignment.Left; n.MaxLineCount = 1; n.Trimming = TextTrimming.CharacterEllipsis; d.DrawText(n, new Point(lx + 20, yy + row / 2 - n.Height / 2));
            }
        }
    }

    /// <summary>Feixe de andamento. Sem porcentagem conhecida, um pulso percorre a linha.</summary>
    public class Beam : Animated
    {
        double pct = -1, shown; DateTime start = DateTime.Now; public string Caption = "";
        public Beam() { Height = 46; Margin = new Thickness(0, 14, 0, 0); }
        public void Begin() { pct = -1; shown = 0; Caption = ""; start = DateTime.Now; InvalidateVisual(); }
        public void Set(double p) { pct = p; if (!Pal.Motion) shown = p; if (p >= 0 && p < shown - 5) shown = p; InvalidateVisual(); }
        protected override void Step(double dt) { if (pct >= 0) shown += (pct - shown) * (1 - Math.Exp(-dt * 5)); }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth; if (w < 60) return; double y = 32; d.DrawLine(Pal.P(Pal.CLine, 1, 4), new Point(0, y), new Point(w, y)); var el = DateTime.Now - start; string time = (int)el.TotalMinutes + ":" + el.Seconds.ToString("00");
            var l = Pal.T(pct >= 0 ? pct.ToString("0") + "%" : "Trabalhando", 15, Pal.Tx, Pal.Disp, FontWeights.Normal, this); l.TextAlignment = TextAlignment.Left; d.DrawText(l, new Point(0, 6)); var r = Pal.T(time, 13, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this); r.TextAlignment = TextAlignment.Right; d.DrawText(r, new Point(w, 8));
            double a, b; if (pct >= 0) { a = 0; b = w * Math.Min(100, shown) / 100; } else { double k = Time * .55 % 1.3; a = Math.Max(0, (k - .3) * w); b = Math.Min(w, k * w); if (!Pal.Motion) { a = 0; b = w; } } if (b <= a) return;
            d.DrawLine(Pal.P(Pal.CCy, .14, 14), new Point(a, y), new Point(b, y)); d.DrawLine(Pal.P(Pal.CCy, 1, 4), new Point(a, y), new Point(b, y)); d.DrawLine(Pal.P(Colors.White, .7, 1.2), new Point(a, y), new Point(b, y)); d.DrawEllipse(Pal.B(Color.FromArgb(70, 141, 235, 255)), null, new Point(b, y), 12, 8); d.DrawEllipse(Brushes.White, null, new Point(b, y), 4, 4);
        }
    }

    /// <summary>Anel de andamento das tarefas longas do Windows (DISM, SFC, chkdsk).</summary>
    public class Ring : Animated, IToolView
    {
        double pct = -1, shown; bool on; string idle; public Ring(string idleText) { Height = 210; Margin = new Thickness(0, 0, 0, 14); idle = idleText; HorizontalAlignment = HorizontalAlignment.Left; Width = 230; }
        public void Work(bool w) { if (!w && on && pct >= 99) idle = "Concluído"; on = w; if (w) { pct = -1; shown = 0; } InvalidateVisual(); } public void Advance(double p) { pct = p; if (p < shown) shown = p; InvalidateVisual(); } public void Reload() { }
        protected override void Step(double dt) { if (pct >= 0) shown += (pct - shown) * (1 - Math.Exp(-dt * 5)); }
        protected override void OnRender(DrawingContext d)
        {
            double r = ActualHeight / 2 - 16; var c = new Point(ActualWidth / 2, ActualHeight / 2); double v = Pal.Motion ? shown : Math.Max(0, pct);
            for (int i = 0; i < 60; i++) { double a = (i * 6 - 90) * Math.PI / 180; bool lit = on && (pct >= 0 ? i < v * .6 : (i - (int)(Time * 26) % 60 + 60) % 60 > 44); var p = Pal.P(lit ? Pal.CCy : Pal.CLine, 1, 4.5); Point p0 = new Point(c.X + r * .84 * Math.Cos(a), c.Y + r * .84 * Math.Sin(a)), p1 = new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); if (lit) d.DrawLine(Pal.P(Pal.CCy, .16, 11), p0, p1); d.DrawLine(p, p0, p1); }
            d.DrawEllipse(null, Pal.P(on ? Pal.CCy : Pal.CLine, on ? .8 : 1, 1.4), c, r * .72, r * .72); string s = on ? (pct >= 0 ? v.ToString("0") + "%" : "…") : idle; var t = Pal.T(s, s.Length > 6 ? 17 : 36, Pal.Tx, Pal.Disp, FontWeights.Light, this, r * 1.3); d.DrawText(t, new Point(c.X - r * .65, c.Y - t.Height / 2));
        }
    }

    /// <summary>Mapa do disco: cada quadro é uma região. Ciano = arquivos inteiros, âmbar = arquivos em pedaços, escuro = livre.</summary>
    public class DiskMapView : Animated
    {
        const int Cols = 72; DiskMap.Result map; double born; public bool Busy; string msg = "Lendo o mapa do disco…"; readonly Dictionary<int, Brush> cache = new Dictionary<int, Brush>();
        public DiskMapView() { Height = 250; Margin = new Thickness(0, 0, 0, 14); }
        public void Set(DiskMap.Result m, string error) { map = m; msg = error; born = Time; InvalidateVisual(); if (m != null) System.Windows.Automation.AutomationProperties.SetName(this, m.Summary); }
        Brush Cell(DiskMap.Result m, int i) { int u = (int)(m.Used[i] * 9.99), f = (int)(m.Frag[i] * 9.99), k = u * 100 + f; Brush b; if (cache.TryGetValue(k, out b)) return b; Func<Color, Color, double, Color> mix = (x, y, t) => Color.FromRgb((byte)(x.R + (y.R - x.R) * t), (byte)(x.G + (y.G - x.G) * t), (byte)(x.B + (y.B - x.B) * t)); var dark = Pal.C("#0B2532"); return cache[k] = Pal.B(mix(dark, mix(Pal.C("#58C4DE"), Pal.CAmb, Math.Min(1, f / 5.0)), u == 0 && m.Used[i] < .004 ? 0 : .25 + .75 * u / 9)); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 760), rows = DiskMap.Cells / Cols, s = Math.Min(w / Cols, 200 / rows); if (w < 100) return; var fam = new FontFamily("Segoe UI"); double t = Time - born; int scan = Busy ? (int)(Time * 26) % (Cols + 14) : -99;
            for (int i = 0; i < DiskMap.Cells; i++) { int x = i % Cols, y = i / Cols; double k = map == null ? .5 + .5 * Math.Sin(Time * 4 - (x + y) * .25) : Pal.Motion ? Math.Max(0, Math.Min(1, t * 3 - (x + y) * .03)) : 1; Brush b = map == null ? Pal.B(Color.FromArgb((byte)(40 + 60 * k), 22, 69, 90)) : k >= 1 ? Cell(map, i) : k <= 0 ? Pal.Line : Cell(map, i); var rc = new Rect(x * s, y * s, s - 1.4, s - 1.4); d.DrawRectangle(b, null, rc); int q = scan - x; if (q >= 0 && q < 7) d.DrawRectangle(Pal.B(Color.FromArgb((byte)(170 - q * 24), 227, 246, 251)), null, rc); }
            double ly = rows * s + 8; if (map == null) { var m = Pal.T(msg ?? "", 14, Pal.Mut, fam, FontWeights.Normal, this); m.TextAlignment = TextAlignment.Left; d.DrawText(m, new Point(0, ly)); return; }
            double lx = 0; foreach (var g in new[] { Tuple.Create("Arquivos inteiros", Pal.C("#58C4DE")), Tuple.Create("Arquivos em pedaços", Pal.CAmb), Tuple.Create("Livre", Pal.C("#0B2532")) }) { d.DrawRectangle(Pal.B(g.Item2), Pal.P(Pal.CLine, 1, 1), new Rect(lx, ly + 4, 11, 11)); var n = Pal.T(g.Item1, 13, Pal.Mut, fam, FontWeights.Normal, this); n.TextAlignment = TextAlignment.Left; d.DrawText(n, new Point(lx + 17, ly)); lx += n.Width + 38; }
            var z = Pal.T(map.Summary, 13.5, Pal.Tx, fam, FontWeights.Normal, this, w); z.TextAlignment = TextAlignment.Left; d.DrawText(z, new Point(0, ly + 21));
        }
    }

    /// <summary>Blocos de um SSD: com o TRIM ligado, os liberados são apagados pela varredura; desligado, eles se acumulam.</summary>
    public class TrimView : Animated
    {
        public bool? On; public TrimView() { Height = 96; Margin = new Thickness(0, 0, 0, 14); }
        protected override void OnRender(DrawingContext d)
        {
            const int C = 48, R = 5; double s = Math.Min(ActualWidth, 620) / C; double head = Time * 11 % (C + 12);
            for (int i = 0; i < C * R; i++) { int x = i % C, y = i / C, h = (int)((uint)(i * 2654435761L) >> 9) % 100; bool used = h < 46, stale = h >= 46 && h < 78; double q = head - x; double a = stale ? (On == true ? (Pal.Motion ? Math.Max(0, Math.Min(1, q < 0 ? 1 : 1 - q / 3)) : 0) : 1) : 0; Color c = used ? Pal.C("#58C4DE") : a > 0 ? Color.FromArgb((byte)(255 * a), 255, 166, 61) : Pal.C("#0B2532"); var r = new Rect(x * s, y * s, s - 2, s - 2); d.DrawRectangle(Pal.B(Pal.C("#0B2532")), null, r); d.DrawRectangle(Pal.B(c), null, r); if (On == true && Pal.Motion && q >= 0 && q < 1) d.DrawRectangle(Pal.B(Color.FromArgb(150, 227, 246, 251)), null, r); }
            var t = Pal.T(On == null ? "" : On == true ? "Em uso (ciano). Os blocos já liberados (âmbar) são apagados em segundo plano." : "Em uso (ciano). Os blocos já liberados (âmbar) ficam ocupando o SSD.", 13, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this); t.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(0, R * s + 8));
        }
    }

    /// <summary>Computador, roteador e internet, com os pacotes em movimento.</summary>
    public class NetView : Animated, IToolView
    {
        bool on; double flash = -9; public string Left = "Computador", Mid = "Roteador", Right = "Internet", Info = ""; public Func<string> Query;
        public NetView() { Height = 128; Margin = new Thickness(0, 0, 0, 14); Loaded += (s, e) => Reload(); }
        public void Work(bool w) { if (on && !w) flash = Time; on = w; InvalidateVisual(); } public void Advance(double p) { }
        public async void Reload() { if (Query == null) return; try { Info = await System.Threading.Tasks.Task.Run(Query); } catch { Info = ""; } InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 620), y = 34; var x = new[] { 60, w / 2, w - 60 }; double fl = !Pal.Motion ? 0 : Math.Max(0, 1 - (Time - flash) / 1.6);
            for (int i = 0; i < 2; i++) { var c = on && i == 0 ? Pal.CAmb : Pal.CCy; d.DrawLine(Pal.P(c, .12 + .3 * fl, 12), new Point(x[i] + 16, y), new Point(x[i + 1] - 16, y)); d.DrawLine(Pal.P(c, on && i == 0 ? .5 : .9, 1.5), new Point(x[i] + 16, y), new Point(x[i + 1] - 16, y)); double span = x[i + 1] - x[i] - 32; if (!(on && i == 0)) for (int k = 0; k < 4; k++) { double q = (Time * .35 + k * .25) % 1; if (k % 2 == 1) q = 1 - q; d.DrawRectangle(k % 2 == 1 ? Pal.Tx : Pal.Cy, null, new Rect(x[i] + 16 + span * q - 5, y - 2.5, 10, 5)); } else { double q = .5 + .42 * Math.Sin(Time * 5); d.DrawEllipse(Pal.Amb, null, new Point(x[i] + 16 + span * q, y), 4, 4); } }
            var nm = new[] { Left, Mid, Right }; for (int i = 0; i < 3; i++) { var c = on && i < 2 ? Pal.CAmb : Pal.CCy; d.DrawEllipse(null, Pal.P(c, .15 + .4 * fl, 13), new Point(x[i], y), 13, 13); d.DrawEllipse(Pal.B(Pal.C("#02070B")), Pal.P(c, 1, 3), new Point(x[i], y), 13, 13); d.DrawText(Pal.T(nm[i], 14.5, Pal.Tx, Pal.Disp, FontWeights.Normal, this), new Point(x[i], 56)); }
            var t = Pal.T(Info ?? "", 13.5, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this, w); t.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(0, 90));
        }
    }

    /// <summary>Linha do tempo com os pontos de restauração existentes.</summary>
    public class TimelineView : Animated, IToolView
    {
        List<Tuple<DateTime, string>> pts; readonly Func<List<Tuple<DateTime, string>>> query; readonly string empty; bool on;
        public TimelineView(Func<List<Tuple<DateTime, string>>> q, string none) { query = q; empty = none; Height = 118; Margin = new Thickness(0, 0, 0, 14); Loaded += (s, e) => Reload(); }
        public void Work(bool w) { on = w; } public void Advance(double p) { }
        public async void Reload() { try { pts = (await System.Threading.Tasks.Task.Run(query)).OrderBy(p => p.Item1).ToList(); } catch { pts = new List<Tuple<DateTime, string>>(); } InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double w = Math.Min(ActualWidth, 700) - 20, y = 36; var fam = new FontFamily("Segoe UI"); d.DrawLine(Pal.P(Pal.CLine, 1, 2), new Point(10, y), new Point(w, y)); d.DrawEllipse(Pal.B(Pal.C("#02070B")), Pal.P(Pal.CTx, 1, 2), new Point(w, y), 6, 6); if (on) { double k = Pal.Motion ? .5 + .5 * Math.Sin(Time * 6) : 1; d.DrawEllipse(Pal.B(Color.FromArgb((byte)(120 * k), 141, 235, 255)), null, new Point(w, y), 14, 14); } var h = Pal.T("Hoje", 13, Pal.Mut, fam, FontWeights.Normal, this); d.DrawText(h, new Point(w - 4, y + 14)); if (pts == null) return;
            if (pts.Count > 0) { double days = Math.Max(1, (DateTime.Now - pts[0].Item1).TotalDays); double lastX = -99; foreach (var p in pts) { double x = 24 + (w - 60) * (1 - (DateTime.Now - p.Item1).TotalDays / days); d.DrawEllipse(null, Pal.P(Pal.CCy, .2, 10), new Point(x, y), 7, 7); d.DrawEllipse(Pal.Cy, null, new Point(x, y), 5, 5); if (x - lastX > 62 && x < w - 40) { d.DrawText(Pal.T(p.Item1.ToString("dd/MM"), 13, Pal.Tx, fam, FontWeights.Normal, this), new Point(x, y + 14)); lastX = x; } } }
            var t = Pal.T(pts.Count == 0 ? empty : (pts.Count == 1 ? "1 ponto guardado" : pts.Count + " pontos guardados") + ". Mais recente: " + pts.Last().Item1.ToString("dd/MM/yyyy HH:mm") + ", " + pts.Last().Item2, 13.5, Pal.Mut, fam, FontWeights.Normal, this, w); t.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(0, 78));
        }
    }

    /// <summary>Escudo em camadas: cada anel aceso é uma proteção ligada.</summary>
    public class ShieldView : Animated, IToolView
    {
        readonly Func<int[]> score; readonly string text, idle; bool on; double shown; public ShieldView(Func<int[]> s, string t, string before = null) { score = s; text = t; idle = before; Height = 210; Margin = new Thickness(0, 0, 0, 14); }
        public void Work(bool w) { on = w; InvalidateVisual(); } public void Advance(double p) { } public void Reload() { InvalidateVisual(); }
        protected override void Step(double dt) { var s = score(); shown += ((s[1] == 0 ? 0 : (double)s[0] / s[1]) - shown) * (1 - Math.Exp(-dt * 4)); }
        static Geometry Shape(double cx, double cy, double w, double h) { var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new Point(cx, cy - h), true, true); c.LineTo(new Point(cx + w, cy - h * .66), true, true); c.LineTo(new Point(cx + w, cy + h * .05), true, true); c.BezierTo(new Point(cx + w * .96, cy + h * .55), new Point(cx + w * .45, cy + h * .86), new Point(cx, cy + h), true, true); c.BezierTo(new Point(cx - w * .45, cy + h * .86), new Point(cx - w * .96, cy + h * .55), new Point(cx - w, cy + h * .05), true, true); c.LineTo(new Point(cx - w, cy - h * .66), true, true); } g.Freeze(); return g; }
        protected override void OnRender(DrawingContext d)
        {
            var s = score(); int all = Math.Max(1, s[1]); double k = Math.Max(0, Pal.Motion ? shown : (double)s[0] / all), h = ActualHeight / 2 - 10, cy = ActualHeight / 2, cx = h * .86 + 12; int rings = Math.Min(all, 6); var core = s[1] > 0 && s[0] == s[1] ? Pal.CCy : Pal.CAmb;
            var body = Shape(cx, cy, h * .84, h); d.DrawGeometry(new RadialGradientBrush(Color.FromArgb(200, 9, 30, 42), Color.FromArgb(230, 2, 9, 14)), Pal.P(Pal.CLine, 1, 1.5), body); d.PushClip(new RectangleGeometry(k < .005 ? new Rect() : new Rect(0, cy + h - 2 * h * k, cx * 2 + 20, 2 * h * k + 12))); d.DrawGeometry(null, Pal.P(core, .15, 12), body); for (int i = 0; i < rings; i++) { double z = 1 - i * .13; d.DrawGeometry(null, Pal.P(core, 1 - i * .13, i == 0 ? 2.6 : 1.3), Shape(cx, cy, h * .84 * z, h * z)); } d.Pop();
            if (on) { double y = cy - h + (Time * 90) % (2 * h); d.PushClip(body); d.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0, 141, 235, 255), Color.FromArgb(120, 141, 235, 255), 90), null, new Rect(0, y - 40, cx * 2, 40)); d.DrawLine(Pal.P(Pal.CCy, 1, 1.5), new Point(0, y), new Point(cx * 2, y)); d.Pop(); }
            double lx = cx + h * .84 + 34; if (ActualWidth - lx < 100) return; var t = Pal.T(s[1] == 0 ? s[0] < 0 ? "Desligado" : on || idle == null ? "Consultando…" : idle : s[0] + " de " + s[1], 40, Pal.Tx, Pal.Disp, FontWeights.Light, this); t.TextAlignment = TextAlignment.Left; var u = Pal.T(s[1] == 0 ? "" : text, 14, Pal.Mut, new FontFamily("Segoe UI"), FontWeights.Normal, this, Math.Min(330, ActualWidth - lx)); u.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(lx, cy - 34)); d.DrawText(u, new Point(lx, cy + 18));
        }
    }

    /// <summary>Radar da busca de ameaças. Os pontos são os achados: âmbar para conferir, vermelho para agir.</summary>
    public class Radar : Animated, IToolView
    {
        bool on; int warn, crit; string text; bool done; public Radar(string idle) { text = idle; Height = 236; Margin = new Thickness(0, 0, 0, 14); }
        public void Work(bool w) { on = w; InvalidateVisual(); } public void Advance(double p) { } public void Reload() { }
        public void Found(int w, int c, string t) { warn = w; crit = c; text = t; done = true; InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double r = ActualHeight / 2 - 10; var c = new Point(r + 12, ActualHeight / 2); var core = crit > 0 ? Pal.CRed : warn > 0 ? Pal.CAmb : Pal.CCy; d.DrawEllipse(new RadialGradientBrush(Color.FromArgb(200, 9, 30, 42), Color.FromArgb(230, 2, 9, 14)), Pal.P(core, .9, 2), c, r, r); d.DrawEllipse(null, Pal.P(core, .12, 12), c, r, r);
            foreach (var k in new[] { .33, .66 }) d.DrawEllipse(null, Pal.P(Pal.CLine, 1, 1), c, r * k, r * k); d.DrawLine(Pal.P(Pal.CLine, 1, 1), new Point(c.X - r, c.Y), new Point(c.X + r, c.Y)); d.DrawLine(Pal.P(Pal.CLine, 1, 1), new Point(c.X, c.Y - r), new Point(c.X, c.Y + r));
            double ang = Time * 110 % 360; if (on) for (int i = 0; i < 26; i++) { double a = (ang - i * 2) * Math.PI / 180; d.DrawLine(Pal.P(Pal.CCy, .5 * (1 - i / 26.0), 4), c, new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a))); }
            if (done) for (int i = 0; i < Math.Min(24, warn + crit); i++) { double a = i * 137.5, m = r * (.3 + .6 * (i * 61 % 100) / 100), pu = Pal.Motion ? .6 + .4 * Math.Sin(Time * 3 + i) : 1; var p = new Point(c.X + m * Math.Cos(a * Math.PI / 180), c.Y + m * Math.Sin(a * Math.PI / 180)); var q = i < crit ? Pal.CRed : Pal.CAmb; d.DrawEllipse(Pal.B(Color.FromArgb((byte)(80 * pu), q.R, q.G, q.B)), null, p, 11, 11); d.DrawEllipse(Pal.B(q), null, p, 4, 4); }
            double lx = c.X + r + 30; if (ActualWidth - lx < 100) return; var t = Pal.T(on ? "Examinando…" : text, 21, crit > 0 && !on ? Pal.Red : Pal.Tx, Pal.Disp, FontWeights.Light, this, Math.Min(360, ActualWidth - lx)); t.TextAlignment = TextAlignment.Left; d.DrawText(t, new Point(lx, c.Y - t.Height / 2));
        }
    }
}
