using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NetGrid
{
    /// <summary>
    /// Abertura da tela Sobre: um feixe cruza o horizonte, o disco se fecha e o nome do autor é desenhado
    /// a traço de luz antes de acender. Depois resta só um brilho que percorre as letras.
    /// </summary>
    public class AboutScene : Animated
    {
        public string Name1 = "Fernando J. Cordeiro"; Geometry name; double nameW, nameFor;
        public void Restart() { Time = 0; InvalidateVisual(); }
        public void Jump(double t) { Active = false; Time = t; InvalidateVisual(); }
        static double E(double t, double a, double b) { double x = Math.Max(0, Math.Min(1, (t - a) / (b - a))); return 1 - Math.Pow(1 - x, 3); }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight, t = Pal.Motion || !Active ? Time : 99; if (w < 50 || h < 50) return; double cx = w / 2;
            double r = Math.Min(h * .27, w * .16); var c = new Point(cx, r + 22);

            // disco: dois arcos partem do topo e se encontram embaixo
            double k = E(t, .25, 1.5); int n = 64; for (int side = -1; side <= 1; side += 2) { var g = new StreamGeometry(); using (var q = g.Open()) for (int i = 0; i <= n; i++) { double a = -Math.PI / 2 + side * Math.PI * k * i / n; var p = new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); if (i == 0) q.BeginFigure(p, false, false); else q.LineTo(p, true, true); } g.Freeze(); var col = side > 0 ? Pal.CCy : Pal.CAmb; d.DrawGeometry(null, Pal.P(col, .07, 24), g); d.DrawGeometry(null, Pal.P(col, .18, 11), g); d.DrawGeometry(null, Pal.P(col, 1, 3), g); if (k < 1) { double a = -Math.PI / 2 + side * Math.PI * k; d.DrawEllipse(Brushes.White, null, new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)), 4, 4); } }
            double inn = E(t, 1.3, 2.1); if (inn > 0)
            {
                double ri = r * (.52 + .12 * (1 - inn)); d.DrawEllipse(null, Pal.P(Pal.CTx, .12 * inn, 14), c, ri, ri); d.DrawEllipse(null, Pal.P(Pal.CTx, .95 * inn, 2.6), c, ri, ri);
                for (int i = 0; i < 48; i++) { double a = i * Math.PI / 24 + t * .22, wave = .25 + .75 * Math.Pow(Math.Max(0, Math.Cos(a - t * 1.3)), 8), r0 = r * .74, r1 = r * .85; d.DrawLine(Pal.P(i % 12 == 0 ? Pal.CAmb : Pal.CCy, wave * inn, 1.6), new Point(c.X + r0 * Math.Cos(a), c.Y + r0 * Math.Sin(a)), new Point(c.X + r1 * Math.Cos(a), c.Y + r1 * Math.Sin(a))); }
                d.PushOpacity(inn); var v = Pal.T("NETGRID", r * .17, Pal.Tx, Pal.Disp, FontWeights.Normal, this); d.DrawText(v, new Point(c.X, c.Y - v.Height * .85)); var ver = Pal.T(App.Version, r * .12, Pal.Mut, Pal.Disp, FontWeights.Normal, this); d.DrawText(ver, new Point(c.X, c.Y + v.Height * .15)); d.Pop();
            }

            double y = c.Y + r + 26; d.PushOpacity(E(t, 1.6, 2.3)); var by = Pal.T("Criado por", 16, Pal.Mut, Pal.Disp, FontWeights.Normal, this); d.DrawText(by, new Point(cx, y)); d.Pop(); y += 24;
            double size = Math.Min(58, w * .068); if (name == null || nameFor != size) { var ft = Pal.T(Name1, size, Pal.Tx, Pal.Disp, FontWeights.Light, this); ft.TextAlignment = TextAlignment.Left; name = ft.BuildGeometry(new Point(0, 0)); name.Freeze(); nameW = ft.Width; nameFor = size; }
            d.PushTransform(new TranslateTransform(cx - nameW / 2, y));
            double draw = E(t, 1.8, 3.8), lit = E(t, 3.3, 4.4); const double L = 260; // maior contorno de letra nesta escala, em px
            if (draw > 0 && lit < 1) { foreach (var s in new[] { Tuple.Create(.16 * (1 - lit), 8.0), Tuple.Create(1 - lit, 1.4) }) { var pen = new Pen(Pal.B(Color.FromArgb((byte)(255 * s.Item1), 141, 235, 255)), s.Item2) { DashCap = PenLineCap.Flat, DashStyle = new DashStyle(new[] { L * draw / s.Item2, L * 4 / s.Item2 }, 0) }; d.DrawGeometry(null, pen, name); } }
            if (lit > 0)
            {
                d.DrawGeometry(null, Pal.P(Pal.CCy, .10 * lit, 9), name); d.PushOpacity(lit); double sw = ((t - 4.4) % 6) / 6 * 1.6 - .3; if (t < 4.4) sw = -1; Func<double, double> cl = x => Math.Max(0, Math.Min(1, x));
                var br = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Pal.CTx, 0), new GradientStop(Pal.CTx, cl(sw - .1)), new GradientStop(Pal.CCy, cl(sw)), new GradientStop(Pal.CTx, cl(sw + .1)), new GradientStop(Pal.CTx, 1) }, 0); d.DrawGeometry(br, null, name); d.Pop();
            }
            d.Pop();

            double half = Math.Min(w * .42, 620), beam = E(t, 0, 1.1), yl = y + size * 1.42; d.DrawLine(Pal.P(Pal.CCy, .14, 9), new Point(cx - half * beam, yl), new Point(cx + half * beam, yl)); d.DrawLine(Pal.P(Pal.CCy, .9, 1.4), new Point(cx - half * beam, yl), new Point(cx + half * beam, yl));
            if (beam < 1) foreach (int s in new[] { -1, 1 }) d.DrawEllipse(Brushes.White, null, new Point(cx + s * half * beam, yl), 7, 2.4);
        }
    }
}
