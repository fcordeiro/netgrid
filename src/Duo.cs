using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetGrid
{
    /// <summary>
    /// Pilha que vira duas colunas quando a janela é larga. Tudo parte da mesma margem esquerda e nada passa de uma largura
    /// confortável de ler. Em janela estreita a ordem é a dos filhos, como numa pilha comum.
    /// </summary>
    public class Duo : StackPanel
    {
        public const int Full = 0, Left = 1, Right = 2; const double Gap = 56;
        /// <summary>Wide: largura a partir da qual há duas colunas. Column e Single: larguras máximas. Rest: lugar de quem não foi marcado.</summary>
        public double Wide = 1180, Column = 820, Single = 860; public int Rest = Left; public bool Stick;
        static readonly DependencyProperty SlotProperty = DependencyProperty.RegisterAttached("Slot", typeof(int), typeof(Duo), new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
        public static T At<T>(int slot, T e) where T : UIElement { e.SetValue(SlotProperty, slot); return e; }
        /// <summary>Linha invisível que faz as colunas recomeçarem na mesma altura.</summary>
        public static UIElement Break() { return At(Full, new Border()); }

        class Spot { public UIElement E; public Rect R; public int Slot, Block; }
        readonly List<Spot> spots = new List<Spot>(); readonly List<double[]> blocks = new List<double[]>(); // topo, altura da esquerda, altura do bloco
        ScrollViewer view;
        public Duo() { Loaded += (s, e) => { if (Stick && view == null) { view = Parent as ScrollViewer; if (view != null) view.ScrollChanged += (x, y) => Follow(); } }; }

        int SlotOf(UIElement e) { int s = (int)e.GetValue(SlotProperty); return s < 0 ? Rest : s; }
        static bool Blank(UIElement e) { var p = e as StackPanel; return e.Visibility == Visibility.Collapsed || p != null && p.Children.Count == 0; }

        Size Place(double w)
        {
            spots.Clear(); blocks.Clear(); if (double.IsInfinity(w)) w = Single; bool two = w >= Wide; double col = Math.Min(Column, (w - Gap) / 2), all = two ? col * 2 + Gap : Math.Min(w, Single), top = 0, l = 0, r = 0; bool open = false;
            Action close = () => { if (open) { blocks.Add(new[] { top, l, Math.Max(l, r) }); top += Math.Max(l, r); l = r = 0; open = false; } };
            foreach (UIElement e in InternalChildren)
            {
                if (Blank(e)) { e.Measure(new Size(all, double.PositiveInfinity)); spots.Add(new Spot { E = e, R = new Rect(0, top, all, 0) }); continue; }
                int s = two ? SlotOf(e) : Full; if (s == Full) close();
                double cw = s == Full ? e is TextBlock ? Math.Min(all, Single) : all : col; e.Measure(new Size(cw, double.PositiveInfinity)); double h = e.DesiredSize.Height;
                if (s == Full) { spots.Add(new Spot { E = e, R = new Rect(0, top, cw, h) }); top += h; continue; }
                // A primeira peça de cada coluna perde a margem de cima, para as duas começarem alinhadas.
                open = true; double y = s == Left ? l : r, cut = y == 0 && e is FrameworkElement ? ((FrameworkElement)e).Margin.Top : 0;
                spots.Add(new Spot { E = e, R = new Rect(s == Left ? 0 : col + Gap, top + y - cut, cw, h), Slot = s, Block = blocks.Count }); if (s == Left) l += h - cut; else r += h - cut;
            }
            close(); return new Size(all, top);
        }
        protected override Size MeasureOverride(Size a) { return Place(a.Width); }
        protected override Size ArrangeOverride(Size a) { foreach (var s in spots) s.E.Arrange(s.R); Follow(); return a; }

        /// <summary>Com uma lista comprida à direita, o gráfico e os botões da esquerda acompanham a rolagem.</summary>
        void Follow()
        {
            if (!Stick) return; foreach (var s in spots)
            {
                double dy = 0; if (s.Slot == Left && view != null) { var b = blocks[s.Block]; if (b[1] <= view.ViewportHeight) dy = Math.Max(0, Math.Min(view.VerticalOffset - Margin.Top - b[0], b[2] - b[1])); }
                var t = s.E.RenderTransform as TranslateTransform; if (t == null || t.IsFrozen) { if (dy == 0) continue; s.E.RenderTransform = t = new TranslateTransform(); } if (t.Y != dy) t.Y = dy;
            }
        }
    }

    /// <summary>Tela de abertura: em janela grande a composição inteira cresce junto, em vez de só o disco.</summary>
    public class Stage : Decorator
    {
        const double W = 1180, H = 690, Top = 1.4; readonly ScaleTransform k = new ScaleTransform(1, 1);
        public Stage(FrameworkElement c) { c.LayoutTransform = k; Child = c; }
        protected override Size MeasureOverride(Size a) { double z = Math.Max(1, Math.Min(Top, Math.Min(a.Width / W, a.Height / H))); k.ScaleX = k.ScaleY = z; Child.Measure(new Size(Math.Min(a.Width, W * z), a.Height)); return new Size(0, 0); }
        protected override Size ArrangeOverride(Size a) { double w = Math.Min(a.Width, W * k.ScaleX); Child.Arrange(new Rect((a.Width - w) / 2, 0, w, a.Height)); return a; }
    }
}
