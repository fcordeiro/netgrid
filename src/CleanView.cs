using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetGrid
{
    /// <summary>Categoria da limpeza: marca tudo de uma vez ou abre para escolher item por item.</summary>
    public class CategoryRow : StackPanel
    {
        readonly Item cat; readonly CheckBox all; readonly TextBlock size, part; readonly StackPanel inside; readonly Button open; readonly Action changed; readonly List<CheckBox> boxes = new List<CheckBox>(); readonly List<Item> first; bool quiet;
        static TextBlock T(string s, double size, Brush b) { return new TextBlock { Text = s, FontSize = size, Foreground = b, TextWrapping = TextWrapping.Wrap }; }
        public CategoryRow(Item c, Func<string, Action, Button> btn, Action onChange)
        {
            cat = c; changed = onChange; Margin = new Thickness(0, 0, 0, 14);
            // Remarcar a categoria devolve a seleção sugerida; se nada era sugerido, marca o que não exige escolha individual.
            first = c.Items.Where(i => i.Checked).ToList(); if (first.Count == 0) first = c.Items.Where(i => !i.Manual && !i.Locked).ToList();
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); Children.Add(g);
            var text = new StackPanel(); text.Children.Add(T(c.Name, 15.5, Pal.Tx)); if (!string.IsNullOrEmpty(c.Detail)) text.Children.Add(T(c.Detail, 13, Pal.Mut)); part = T("", 13, Pal.Cy); text.Children.Add(part); all = new CheckBox { Content = text }; System.Windows.Automation.AutomationProperties.SetName(all, c.Name); g.Children.Add(all);
            size = T("", 17, Pal.Tx); size.FontFamily = Pal.Disp; size.Margin = new Thickness(16, 0, 16, 0); Grid.SetColumn(size, 1); g.Children.Add(size);
            open = btn("Ver itens", Toggle); open.FontSize = 13; open.Padding = new Thickness(10, 4, 10, 4); open.VerticalAlignment = VerticalAlignment.Top; open.HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(open, 2); g.Children.Add(open);
            inside = new StackPanel { Margin = new Thickness(28, 10, 0, 0), Visibility = Visibility.Collapsed }; Children.Add(inside);
            foreach (var i in c.Items)
            {
                var it = i; var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); var s = new StackPanel(); s.Children.Add(T(i.Name, 14, Pal.Tx)); if (!string.IsNullOrEmpty(i.Detail)) s.Children.Add(T(i.Detail, 12.5, Pal.Mut));
                var b = new CheckBox { Content = s, IsChecked = i.Checked }; System.Windows.Automation.AutomationProperties.SetName(b, i.Name); b.Click += (x, e) => { it.Checked = b.IsChecked == true; Sync(); }; boxes.Add(b); row.Children.Add(b);
                var z = T(i.Bytes > 0 ? Util.Bytes(i.Bytes) : "", 13.5, Pal.Mut); z.Margin = new Thickness(16, 0, 0, 0); Grid.SetColumn(z, 1); row.Children.Add(z); row.Margin = new Thickness(0, 0, 0, 8); inside.Children.Add(row);
            }
            all.Click += (x, e) => { bool on = all.IsChecked == true; foreach (var i in cat.Items) i.Checked = on && first.Contains(i); for (int k = 0; k < boxes.Count; k++) boxes[k].IsChecked = cat.Items[k].Checked; if (on && first.Count == 0 && inside.Visibility != Visibility.Visible) Toggle(); /* aqui só dá para marcar um a um */ Sync(); };
            quiet = true; Sync(); quiet = false;
        }
        public void Toggle() { bool show = inside.Visibility != Visibility.Visible; inside.Visibility = show ? Visibility.Visible : Visibility.Collapsed; open.Content = show ? "Ocultar" : "Ver itens"; }
        void Sync()
        {
            int n = cat.Items.Count(i => i.Checked); cat.Checked = n > 0; all.IsChecked = cat.Checked; long on = cat.Items.Where(i => i.Checked).Sum(i => i.Bytes); size.Text = cat.Bytes == 0 ? "" : Util.Bytes(cat.Bytes); size.Foreground = n > 0 ? Pal.Tx : Pal.Mut;
            part.Text = n > 0 && n < cat.Items.Count ? n + " de " + cat.Items.Count + " itens marcados, " + Util.Bytes(on) : ""; part.Visibility = part.Text == "" ? Visibility.Collapsed : Visibility.Visible; if (!quiet) changed();
        }
    }

    /// <summary>Papel picado: uma explosão só, que cai devagar e some. Posição calculada pelo tempo, sem acumular erro.</summary>
    public class Confetti : Animated
    {
        struct Piece { public double Vx, Vy, Fall, W, H, Spin, Turn, Phase, Sway, Delay; public Brush B; public int Kind; }
        const double Drag = 2.1, Life = 4.6; readonly Piece[] all; public Confetti(int seed)
        {
            Rate = 120; var r = new Random(seed); var ink = new[] { Pal.CCy, Pal.CCy, Pal.CAmb, Pal.CTx, Pal.C("#2BC4A4"), Pal.C("#FFD98A") }.Select(Pal.B).ToArray(); all = new Piece[130];
            for (int i = 0; i < all.Length; i++)
            {
                double a = (-90 + (r.NextDouble() + r.NextDouble() - 1) * 105) * Math.PI / 180, v = 260 + 1050 * Math.Sqrt(r.NextDouble()); int kind = r.Next(10); double w = 5 + r.NextDouble() * 5;
                all[i] = new Piece { Vx = Math.Cos(a) * v * 1.7, Vy = Math.Sin(a) * v, Fall = 95 + r.NextDouble() * 110, W = w, H = kind < 6 ? w * 1.7 : kind < 8 ? w * .8 : 3, Spin = (r.NextDouble() - .5) * 420, Turn = 3 + r.NextDouble() * 6, Phase = r.NextDouble() * 6.28, Sway = 6 + r.NextDouble() * 16, Delay = r.NextDouble() * .09, B = ink[r.Next(ink.Length)], Kind = kind };
            }
        }
        public void Jump(double t) { Active = false; Time = t; InvalidateVisual(); }
        protected override void Step(double dt) { if (Time > Life + .2) { Active = false; Visibility = Visibility.Collapsed; } }
        protected override void OnRender(DrawingContext d)
        {
            double cx = ActualWidth / 2, cy = ActualHeight * .46, k = Math.Min(1.25, Math.Max(.7, ActualHeight / 760)); if (Time < .7) { double q = Time / .7, e = 1 - Math.Pow(1 - q, 3); d.DrawEllipse(null, Pal.P(Pal.CCy, .22 * (1 - q), 1 + 5 * (1 - q)), new Point(cx, cy), 60 + 420 * e, 60 + 420 * e); }
            foreach (var p in all)
            {
                double t = Time - p.Delay; if (t <= 0) continue; double air = (1 - Math.Exp(-Drag * t)) / Drag, x = cx + (p.Vx * air + Math.Sin(t * 2.2 + p.Phase) * p.Sway * Math.Min(1, t)) * k, y = cy + (p.Fall * t + (p.Vy - p.Fall) * air) * k, fade = t < 3 ? 1 : Math.Max(0, 1 - (t - 3) / (Life - 3)); if (fade <= 0 || y > ActualHeight + 20) continue;
                d.PushOpacity(fade); d.PushTransform(new TranslateTransform(x, y)); d.PushTransform(new RotateTransform(p.Phase * 57.3 + p.Spin * t)); d.PushTransform(new ScaleTransform(1, Math.Max(.12, Math.Abs(Math.Cos(t * p.Turn + p.Phase)))));
                if (p.Kind == 6 || p.Kind == 7) d.DrawEllipse(p.B, null, new Point(), p.W * .5, p.W * .5); else d.DrawRoundedRectangle(p.B, null, new Rect(-p.W / 2, -p.H / 2, p.W * (p.Kind > 7 ? 2 : 1), p.H), 1, 1); d.Pop(); d.Pop(); d.Pop(); d.Pop();
            }
        }
    }

    /// <summary>O ganho desenhado: número que sobe e barra com o espaço que acabou de ficar livre em destaque.</summary>
    public class GainView : Animated
    {
        readonly Summary s; public GainView(Summary x) { s = x; Rate = 120; Height = 178; System.Windows.Automation.AutomationProperties.SetName(this, Util.Bytes(x.Gain) + " " + x.Label); }
        public void Jump(double t) { Active = false; Time = t; InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, k = Pal.Motion || !Active ? 1 - Math.Pow(1 - Math.Min(1, Time / 1.3), 4) : 1; var ui = new FontFamily("Segoe UI"); if (w < 100) return;
            var parts = Util.Bytes(s.Gain).Split(' '); double final; double.TryParse(parts[0], out final); string num = (final * k).ToString(parts[0].Contains(",") ? "0.0" : "0");
            var n = Pal.T(num, 74, Pal.Tx, Pal.Disp, FontWeights.Light, this); n.TextAlignment = TextAlignment.Left; var u = Pal.T(parts[1], 28, Pal.Cy, Pal.Disp, FontWeights.Light, this); u.TextAlignment = TextAlignment.Left; double x = (w - n.Width - u.Width - 10) / 2; d.DrawText(n, new Point(x, 0)); d.DrawText(u, new Point(x + n.Width + 10, n.Baseline - u.Baseline));
            d.DrawText(Pal.T(s.Label, 15, Pal.Mut, ui, FontWeights.Normal, this), new Point(w / 2, 88)); if (s.Total <= 0) return;
            const double y = 130; double used = w * Math.Max(0, Math.Min(1, 1 - s.FreeAfter / s.Total)), gain = Math.Min(w - used, Math.Max(s.Gain > 0 ? 3 : 0, w * s.Gain / s.Total)) * k; d.DrawRectangle(Pal.B(Donut.Free), null, new Rect(0, y, w, 8)); d.DrawRectangle(Pal.B(Pal.C("#3F9BC4")), null, new Rect(0, y, used, 8));
            if (gain > 0) { d.DrawRectangle(Pal.B(Color.FromArgb(46, 141, 235, 255)), null, new Rect(used - 4, y - 6, gain + 8, 20)); d.DrawRectangle(Pal.Cy, null, new Rect(used, y, gain, 8)); }
            var l = Pal.T("Livre antes: " + Util.Bytes(s.FreeBefore), 13, Pal.Mut, ui, FontWeights.Normal, this); l.TextAlignment = TextAlignment.Left; d.DrawText(l, new Point(0, y + 18)); var r = Pal.T("Livre agora: " + Util.Bytes(s.FreeAfter), 13, Pal.Tx, ui, FontWeights.Normal, this); r.TextAlignment = TextAlignment.Left; d.DrawText(r, new Point(w - r.Width, y + 18));
        }
    }

    /// <summary>Resumo da limpeza sobre a janela. Com ganho, há confetes; sem ganho, só o resultado.</summary>
    public class Celebration : Grid
    {
        readonly Confetti rain; readonly GainView gain; readonly Button ok;
        public Celebration(Summary s, Func<string, Action, bool, Button> btn, Action close, int seed)
        {
            Background = Pal.B(Color.FromArgb(214, 2, 7, 11)); Focusable = false; KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle); KeyboardNavigation.SetControlTabNavigation(this, KeyboardNavigationMode.Cycle);
            var p = new StackPanel(); p.Children.Add(new TextBlock { Text = s.Gain > 0 ? s.Title : "Limpeza concluída", FontFamily = Pal.Disp, FontSize = 19, Foreground = Pal.Cy, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) });
            if (s.Gain > 0) p.Children.Add(gain = new GainView(s)); else p.Children.Add(new TextBlock { Text = s.Note != null ? "Nenhum espaço foi liberado por enquanto." : s.Lines.Count > 0 ? "Os itens foram limpos, mas o espaço livre não aumentou: outros programas gravaram no disco ao mesmo tempo." : "Os itens marcados foram processados. Nenhum espaço foi liberado agora.", FontSize = 16, Foreground = Pal.Tx, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 16) });
            foreach (var l in s.Lines.Take(9)) { var g = new Grid { Margin = new Thickness(0, 3, 0, 3) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.Children.Add(new TextBlock { Text = l.Item1, FontSize = 14, Foreground = Pal.Mut, TextTrimming = TextTrimming.CharacterEllipsis }); var v = new TextBlock { Text = l.Item2, FontSize = 14, Foreground = Pal.Tx, Margin = new Thickness(16, 0, 0, 0) }; SetColumn(v, 1); g.Children.Add(v); p.Children.Add(g); }
            if (s.Note != null) p.Children.Add(new TextBlock { Text = s.Note, FontSize = 13, Foreground = Pal.Mut, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 14, 0, 0) });
            ok = btn("Concluir", close, true); ok.HorizontalAlignment = HorizontalAlignment.Center; ok.Margin = new Thickness(0, 24, 0, 6); p.Children.Add(ok);
            Children.Add(new Border { Width = 500, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Background = Pal.B(Pal.C("#F206131B")), BorderBrush = Pal.Line, BorderThickness = new Thickness(1), Padding = new Thickness(38, 26, 38, 26), Child = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } });
            if (s.Gain > 0 && Pal.Motion || seed == 1 && s.Gain > 0) Children.Add(rain = new Confetti(seed)); PreviewKeyDown += (x, e) => { if (e.Key == Key.Escape) { e.Handled = true; close(); } }; Loaded += (x, e) => ok.Focus();
        }
        /// <summary>Congela a animação em um instante, para as fotos de teste.</summary>
        public void Jump(double t) { if (rain != null) rain.Jump(t); if (gain != null) gain.Jump(t); }
    }
}
