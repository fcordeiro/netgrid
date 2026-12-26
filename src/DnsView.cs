using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetGrid
{
    /// <summary>Barras de luz com a resposta de cada servidor, que crescem durante o teste. Menor é melhor.</summary>
    public class DnsBars : Animated
    {
        const double Row = 38; readonly Dictionary<DnsHost, double> len = new Dictionary<DnsHost, double>(); public bool On;
        public DnsBars() { Margin = new Thickness(0, 10, 0, 10); }
        public void Fit() { Visibility = On || DnsSet.Rows.Any(h => h.Sent > 0) ? Visibility.Visible : Visibility.Collapsed; Height = Math.Max(1, DnsSet.Rows.Count) * Row + 4; InvalidateVisual(); }
        static double Top(List<DnsHost> l) { return Math.Max(10, l.Where(h => !h.Dead && h.Score > 0).Select(h => h.Score).DefaultIfEmpty(10).Max()); }
        protected override void Step(double dt) { var l = DnsSet.Rows; double top = Top(l), k = 1 - Math.Exp(-dt * 6); foreach (var h in l) { double v; len.TryGetValue(h, out v); len[h] = v + ((h.Dead || h.Score < 0 ? 0 : h.Score / top) - v) * k; } }
        protected override void OnRender(DrawingContext d)
        {
            var l = DnsSet.Rows; double w = Math.Min(ActualWidth, 720), x0 = 178, x1 = w - 178, top = Top(l), y = 0; if (x1 - x0 < 40) return; var ui = new FontFamily("Segoe UI");
            Action<string, double, Brush, FontFamily, double, double, bool> put = (s, size, b, f, x, yy, right) => { var t = Pal.T(s, size, b, f, FontWeights.Normal, this, 176); t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; t.TextAlignment = right ? TextAlignment.Right : TextAlignment.Left; d.DrawText(t, new Point(right ? x - 176 : x, yy)); };
            foreach (var h in l)
            {
                bool best = DnsSet.Tested && h == DnsSet.Best; string tag = h.Current && h.Default ? "atual e padrão" : h.Current ? "atual" : h.Default ? "padrão" : ""; put(h.Name, 14.5, best ? Pal.Cy : Pal.Tx, Pal.Disp, 0, y, false); put(h.Ip + (tag == "" ? "" : " · " + tag), 12, tag == "" ? Pal.Mut : Pal.Amb, ui, 0, y + 17, false);
                double m = y + 16, v; if (!Pal.Motion || !len.TryGetValue(h, out v)) v = h.Dead || h.Score < 0 ? 0 : h.Score / top; double x = x0 + (x1 - x0) * Math.Min(1, v); d.DrawLine(Pal.P(Pal.CLine, .7, 1), new Point(x0, m), new Point(x1, m));
                if (v > .005) { var c = best ? Pal.CCy : Pal.CInfo; d.DrawLine(Pal.P(c, best ? .22 : .08, 13), new Point(x0, m), new Point(x, m)); d.DrawLine(Pal.P(c, best ? 1 : .55, best ? 4 : 3), new Point(x0, m), new Point(x, m)); d.DrawRectangle(Pal.Tx, null, new Rect(x - 2, m - 5, 3, 10)); }
                if (On && !h.Dead && Pal.Motion) { double q = (Time * .9 + y * .013) % 1; d.DrawRectangle(Pal.Amb, null, new Rect(x0 + (x1 - x0) * q - 4, m - 1.5, 8, 3)); }
                put(h.Dead ? "sem resposta" : h.Score < 0 ? (On ? "consultando…" : "ainda não testado") : Util.Ms(h.Score), 15, h.Dead ? Pal.Red : h.Score < 0 ? Pal.Mut : best ? Pal.Cy : Pal.Tx, Pal.Disp, w, y, true);
                if (!h.Dead && h.Fresh >= 0) put("sites novos " + Util.Ms(h.Fresh) + (h.Sent > h.Ok ? " · " + (h.Sent - h.Ok) + (h.Sent - h.Ok == 1 ? " falha" : " falhas") : ""), 12, h.Good ? Pal.Mut : Pal.Amb, ui, w, y + 18, true); y += Row;
            }
        }
    }

    /// <summary>Definir DNS: situação atual, padrão do programa, comparação e as três escolhas.</summary>
    public class DnsPanel : StackPanel, IToolView
    {
        readonly Func<string, Action, Button> btn; readonly TextBlock now, info, saved; readonly WrapPanel undo = new WrapPanel(); readonly DnsBars bars = new DnsBars(); readonly StackPanel choice = new StackPanel(); readonly TextBox main, spare, six; readonly StackPanel edit = new StackPanel(); bool on; int asked;
        static TextBlock T(string s, Brush b, double size = 13.5) { return new TextBlock { Text = s, FontSize = size, Foreground = b, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) }; }
        static TextBox Field(Panel p, string name, double w) { var s = new StackPanel { Margin = new Thickness(0, 0, 12, 8) }; s.Children.Add(T(name, Pal.Mut, 13)); var b = new TextBox { Width = w, FontSize = 14 }; System.Windows.Automation.AutomationProperties.SetName(b, "DNS padrão, " + name); s.Children.Add(b); p.Children.Add(s); return b; }
        public DnsPanel(Func<string, Action, Button> make)
        {
            btn = make; Margin = new Thickness(0, 0, 0, 14); Children.Add(now = T("Consultando o DNS atual…", Pal.Tx, 15)); Children.Add(info = T("", Pal.Amb)); Children.Add(undo); Children.Add(choice); // a escolha vem no alto, visível sem rolar
            edit.Margin = new Thickness(0, 12, 0, 0); edit.Children.Add(new TextBlock { Text = "DNS padrão do programa", FontSize = 17, Foreground = Pal.Cy, FontFamily = Pal.Disp, Margin = new Thickness(0, 0, 0, 2) }); edit.Children.Add(T("Use o do seu provedor, se quiser. Ele entra no teste e fica salvo para as próximas vezes.", Pal.Mut)); var row = new WrapPanel(); main = Field(row, "Principal", 140); spare = Field(row, "Reserva (opcional)", 140); six = Field(row, "IPv6 (opcional)", 230);
            var act = new WrapPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) }; var ok = btn("Salvar padrão", () => Save(main.Text, spare.Text, six.Text)); ok.Margin = new Thickness(0, 0, 8, 0); act.Children.Add(ok); act.Children.Add(btn("Voltar para 8.8.8.8", () => { var f = DnsSet.Factory.Split(','); Save(f[0], f[1], ""); })); edit.Children.Add(row); edit.Children.Add(act); edit.Children.Add(saved = T("", Pal.Cy)); Children.Add(edit); Fill();
            Children.Add(bars); bars.Fit(); Loaded += (s, e) => { if (!on) Reload(); };
        }
        void Fill() { var d = DnsSet.Default; main.Text = d.V4[0]; spare.Text = d.V4.Count > 1 ? d.V4[1] : ""; six.Text = (Config.Get("dnsPadrao") ?? "").Split(',').FirstOrDefault(x => x.Contains(":")) ?? ""; }
        void Save(string a, string b, string c)
        {
            string e = DnsSet.SaveDefault(a, b, c); saved.Foreground = e == null ? Pal.Cy : Pal.Amb; saved.Text = e ?? "Padrão salvo: " + string.Join(" e ", DnsSet.Default.V4) + "."; if (e != null) return; Fill(); DnsSet.Tested = false; DnsSet.Best = null; choice.Children.Clear(); Reload(); // a comparação anterior não incluía este servidor
        }
        public void Work(bool w) { on = w; bars.On = w; edit.IsEnabled = undo.IsEnabled = !w; choice.IsEnabled = !w; if (w) { choice.Children.Clear(); info.Text = ""; info.Visibility = Visibility.Collapsed; } bars.Fit(); }
        public void Advance(double p) { bars.Fit(); }
        void Do(Action<Action<string>> f) { if (Maintenance.OnDo != null) Maintenance.OnDo(f); }

        public async void Reload()
        {
            int me = ++asked; DnsState s; try { s = await Task.Run(() => DnsSet.State()); } catch { if (me == asked) now.Text = "Não foi possível consultar o DNS atual."; return; } if (me != asked || on) return;
            var fresh = DnsSet.Candidates(s); if (!DnsSet.Tested) DnsSet.Rows = fresh; else { string c = fresh.Where(x => x.Current).Select(x => x.Ip).FirstOrDefault(); foreach (var h in DnsSet.Rows) h.Current = h.Ip == c; DnsSet.Best = DnsSet.Pick(DnsSet.Rows); }
            bars.Fit(); undo.Children.Clear(); choice.Children.Clear(); string warn = "";
            if (!s.Online) { now.Text = "O computador não está conectado a uma rede."; return; }
            now.Text = "DNS atual: " + (s.V4.Count + s.V6.Count == 0 ? "nenhum" : string.Join(" e ", s.V4.Count > 0 ? s.V4 : s.V6)) + (s.Label == "" ? "" : ", " + s.Label) + (s.Auto ? " · automático, vem da rede" : " · definido neste computador") + " · " + s.Adapter;
            if (s.Domain) warn += "Este computador pertence a uma empresa: trocar o DNS pode impedir o acesso aos sistemas internos. "; if (s.Filter) warn += "O DNS atual bloqueia conteúdo ou propaganda. Ao trocar, esse filtro deixa de valer. "; if (s.Encrypted) warn += "O DNS atual usa criptografia (DoH). O novo passa a funcionar sem ela, até você ativá-la nas Configurações do Windows. "; info.Text = warn.Trim(); info.Visibility = info.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            if (s.CanUndo && Util.IsAdmin) { var u = btn("Desfazer a última troca", () => Do(DnsSet.Undo)); u.Margin = new Thickness(0, 8, 0, 0); undo.Children.Add(u); }
            if (DnsSet.Tested && DnsSet.Best != null) Offer(s);
        }
        void Offer(DnsState s)
        {
            var best = DnsSet.Best; var def = DnsSet.Default; var cur = DnsSet.Rows.FirstOrDefault(h => h.Current); var p = new StackPanel(); bool same = best.Current; string why;
            if (same) why = "Trocar não traria ganho perceptível nesta rede."; else if (cur == null || !cur.Good) why = "O DNS atual falhou em parte das consultas ou não respondeu."; else why = "Respondeu em " + Util.Ms(best.Score) + ", contra " + Util.Ms(cur.Score) + " do atual.";
            p.Children.Add(new TextBlock { Text = same ? "Recomendado: manter o atual" + (best.Name == "DNS atual" ? "" : ", " + best.Name) : "Recomendado: " + best.Name + ", " + best.Ip, FontSize = 20, FontFamily = Pal.Disp, Foreground = Pal.Cy, TextWrapping = TextWrapping.Wrap }); p.Children.Add(T(why + " O teste usa consultas comuns, sem criptografia, e vale para este momento.", Pal.Tx, 14)); var w = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            Action<Button> add = b => { b.Margin = new Thickness(0, 0, 10, 8); w.Children.Add(b); }; if (!same) add(btn("Usar o recomendado", () => Do(l => DnsSet.Apply(best, l))));
            add(btn("Manter o atual", () => { choice.Children.Clear(); choice.Children.Add(T("Nada foi alterado: o DNS atual continua em uso.", Pal.Cy, 14.5)); })); if (cur == null || !def.V4.SequenceEqual(s.V4) || s.Auto) add(btn("Usar o DNS padrão (" + def.V4[0] + ")", () => Do(l => DnsSet.Apply(def, l)))); p.Children.Add(w);
            choice.Children.Add(new Border { Background = Pal.Panel, BorderBrush = Pal.Cy, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(20, 14, 20, 10), Margin = new Thickness(0, 12, 0, 4), Child = p });
        }
        /// <summary>Usado pela automação de teste: aciona de verdade um botão do painel.</summary>
        public Button Find(string text) { return All(this).FirstOrDefault(b => (b.Content as string ?? "").StartsWith(text)); }
        static IEnumerable<Button> All(DependencyObject o) { foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) { if (c is Button) yield return (Button)c; else foreach (var x in All(c)) yield return x; } }
    }
}
