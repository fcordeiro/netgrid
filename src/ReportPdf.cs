using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace NetGrid
{
    /// <summary>Gravador de PDF mínimo: páginas A4, texto selecionável com as fontes do Windows embutidas e formas simples. Não usa navegador nem impressora.</summary>
    sealed class PdfDoc
    {
        public const double W = 595.28, H = 841.89, M = 46, Bottom = H - 52;
        public sealed class Font
        {
            public string Id; public GlyphTypeface Face; public readonly SortedDictionary<ushort, int> Used = new SortedDictionary<ushort, int>();
            ushort Glyph(int cp) { ushort g; if (Face.CharacterToGlyphMap.TryGetValue(cp, out g)) return g; return Face.CharacterToGlyphMap.TryGetValue('?', out g) ? g : (ushort)0; }
            static IEnumerable<int> Points(string s) { for (int i = 0; i < s.Length; i++) { if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) yield return char.ConvertToUtf32(s[i], s[++i]); else if (!char.IsControl(s[i])) yield return s[i]; } }
            public double Width(string s, double size) { return Points(s).Sum(c => Face.AdvanceWidths[Glyph(c)]) * size; }
            public string Hex(string s) { var b = new StringBuilder(); foreach (int c in Points(s)) { ushort g = Glyph(c); if (!Used.ContainsKey(g)) Used[g] = Face.CharacterToGlyphMap.ContainsKey(c) ? c : '?'; b.Append(g.ToString("X4")); } return b.ToString(); }
        }
        public struct Run { public Font F; public string S; public Run(Font f, string s) { F = f; S = s; } }

        public readonly List<StringBuilder> Pages = new List<StringBuilder>(); readonly List<Font> fonts = new List<Font>(); StringBuilder pg; public double Y;
        public Font AddFont(string family, FontWeight w)
        {
            GlyphTypeface g; if (!new Typeface(new FontFamily(family), FontStyles.Normal, w, FontStretches.Normal).TryGetGlyphTypeface(out g)) throw new Exception("a fonte " + family + " não foi encontrada no Windows");
            var f = new Font { Id = "F" + fonts.Count, Face = g }; fonts.Add(f); return f;
        }
        static string N(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        static string Rgb(int c) { return N((c >> 16 & 255) / 255.0) + " " + N((c >> 8 & 255) / 255.0) + " " + N((c & 255) / 255.0); }

        public void NewPage() { pg = new StringBuilder(); Pages.Add(pg); Y = M; }
        public void Room(double h) { if (Y + h > Bottom && Y > M) NewPage(); }
        public void On(int page) { pg = Pages[page]; }
        public void Rect(double x, double y, double w, double h, int color) { pg.Append(Rgb(color) + " rg " + N(x) + " " + N(H - y - h) + " " + N(w) + " " + N(h) + " re f\n"); }
        public void Ring(double x, double y, double r, int color)
        {
            double k = r * .5523, c = H - y; pg.Append("1 1 1 rg " + Rgb(color) + " RG 2.2 w " + N(x + r) + " " + N(c) + " m ");
            foreach (var q in new[] { new[] { r, k, k, r, 0, r }, new[] { -k, r, -r, k, -r, 0 }, new[] { -r, -k, -k, -r, 0, -r }, new[] { k, -r, r, -k, r, 0 } }) pg.Append(string.Join(" ", q.Select((v, i) => N(i % 2 == 0 ? x + v : c + v))) + " c ");
            pg.Append("b\n");
        }
        public void Text(Font f, double size, int color, double x, double baseline, string s) { pg.Append("BT /" + f.Id + " " + N(size) + " Tf " + Rgb(color) + " rg " + N(x) + " " + N(H - baseline) + " Td <" + f.Hex(s) + "> Tj ET\n"); }

        /// <summary>Quebra em linhas; palavras maiores que a coluna (endereços, nomes de servidor) são partidas.</summary>
        public static List<List<Run>> Wrap(double size, double width, params Run[] runs)
        {
            var lines = new List<List<Run>>(); var cur = new List<Run>(); double x = 0; Action flush = () => { lines.Add(cur); cur = new List<Run>(); x = 0; };
            foreach (var r in runs)
            {
                var para = (r.S ?? "").Replace("\r", "").Split('\n');
                for (int p = 0; p < para.Length; p++)
                {
                    if (p > 0) flush();
                    foreach (string word in para[p].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string t = word; double sp = cur.Count > 0 ? r.F.Width(" ", size) : 0, w = r.F.Width(t, size);
                        if (cur.Count > 0 && x + sp + w > width) { flush(); sp = 0; }
                        while (w > width && t.Length > 1) { int n = 1; while (n < t.Length - 1 && r.F.Width(t.Substring(0, n + 1), size) <= width) n++; if (char.IsHighSurrogate(t[n - 1])) n = n > 1 ? n - 1 : n + 1; if (n >= t.Length) break; cur.Add(new Run(r.F, t.Substring(0, n))); flush(); t = t.Substring(n); w = r.F.Width(t, size); }
                        cur.Add(new Run(r.F, (sp > 0 ? " " : "") + t)); x += sp + w;
                    }
                }
            }
            if (cur.Count > 0 || lines.Count == 0) lines.Add(cur); return lines;
        }
        public void Line(List<Run> line, double size, int color, double x, double top, double lead)
        {
            for (int i = 0; i < line.Count;) { var f = line[i].F; var s = new StringBuilder(); while (i < line.Count && line[i].F == f) s.Append(line[i++].S); string t = s.ToString(); Text(f, size, color, x, top + lead * .5 + size * .36, t); x += f.Width(t, size); }
        }

        // ---------- arquivo ----------
        static byte[] Deflate(byte[] d)
        {
            using (var m = new MemoryStream()) { m.WriteByte(0x78); m.WriteByte(0x9C); using (var z = new DeflateStream(m, CompressionLevel.Optimal, true)) z.Write(d, 0, d.Length); uint a = 1, b = 0; foreach (byte v in d) { a = (a + v) % 65521; b = (b + a) % 65521; } foreach (uint v in new[] { b >> 8, b & 255, a >> 8, a & 255 }) m.WriteByte((byte)v); return m.ToArray(); }
        }
        static string U16(string s) { return "<FEFF" + string.Concat((s ?? "").Select(c => ((int)c).ToString("X4"))) + ">"; }
        public void Save(string path, string title, string author)
        {
            var body = new List<byte[]>(); Func<string, int> add = s => { body.Add(Encoding.ASCII.GetBytes(s)); return body.Count; };
            Func<byte[], string, int> stream = (d, extra) => { var z = Deflate(d); body.Add(Encoding.ASCII.GetBytes("<</Length " + z.Length + "/Filter/FlateDecode" + extra + ">>\nstream\n").Concat(z).Concat(Encoding.ASCII.GetBytes("\nendstream")).ToArray()); return body.Count; };
            add(""); add(""); var res = new StringBuilder("<</Font<<"); // 1 = catálogo, 2 = páginas
            foreach (var f in fonts.Where(x => x.Used.Count > 0))
            {
                var g = f.Face; var keep = new List<ushort>(f.Used.Keys); if (!keep.Contains(0)) keep.Add(0); var ttf = g.ComputeSubset(keep); int file = stream(ttf, "/Length1 " + ttf.Length);
                string name = "NGFNT" + (char)('A' + fonts.IndexOf(f)) + "+" + new string(g.Win32FamilyNames.Values.First().Where(char.IsLetterOrDigit).Where(c => c < 128).ToArray()) + "-W" + g.Weight.ToOpenTypeWeight();
                int desc = add("<</Type/FontDescriptor/FontName/" + name + "/Flags 4/FontBBox[-600 -400 2000 1200]/ItalicAngle 0/Ascent " + N(g.Baseline * 1000) + "/Descent " + N((g.Baseline - g.Height) * 1000) + "/CapHeight " + N(g.CapsHeight * 1000) + "/StemV " + g.Weight.ToOpenTypeWeight() / 5 + "/FontFile2 " + file + " 0 R>>");
                int cid = add("<</Type/Font/Subtype/CIDFontType2/BaseFont/" + name + "/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/FontDescriptor " + desc + " 0 R/CIDToGIDMap/Identity/W[" + string.Concat(f.Used.Keys.Select(k => k + "[" + N(g.AdvanceWidths[k] * 1000) + "]")) + "]>>");
                var cm = new StringBuilder("/CIDInit/ProcSet findresource begin 12 dict begin begincmap/CIDSystemInfo<</Registry(Adobe)/Ordering(UCS)/Supplement 0>>def/CMapName/Adobe-Identity-UCS def/CMapType 2 def\n1 begincodespacerange<0000><FFFF>endcodespacerange\n"); var all = f.Used.ToList();
                for (int i = 0; i < all.Count; i += 100) { var part = all.Skip(i).Take(100).ToList(); cm.Append(part.Count + " beginbfchar\n"); foreach (var k in part) cm.Append("<" + k.Key.ToString("X4") + "><" + string.Concat(char.ConvertFromUtf32(k.Value).Select(c => ((int)c).ToString("X4"))) + ">\n"); cm.Append("endbfchar\n"); }
                cm.Append("endcmap CMapName currentdict/CMap defineresource pop end end"); int uni = stream(Encoding.ASCII.GetBytes(cm.ToString()), "");
                res.Append("/" + f.Id + " " + add("<</Type/Font/Subtype/Type0/BaseFont/" + name + "/Encoding/Identity-H/DescendantFonts[" + cid + " 0 R]/ToUnicode " + uni + " 0 R>>") + " 0 R");
            }
            int rs = add(res + ">>>>"); var kids = new List<int>();
            foreach (var p in Pages) { int c = stream(Encoding.ASCII.GetBytes(p.ToString()), ""); kids.Add(add("<</Type/Page/Parent 2 0 R/MediaBox[0 0 " + N(W) + " " + N(H) + "]/Resources " + rs + " 0 R/Contents " + c + " 0 R>>")); }
            int info = add("<</Title" + U16(title) + "/Author" + U16(author) + "/Creator" + U16("NetGrid " + App.Version) + ">>");
            body[0] = Encoding.ASCII.GetBytes("<</Type/Catalog/Pages 2 0 R/Lang(pt-BR)/ViewerPreferences<</DisplayDocTitle true>>>>"); body[1] = Encoding.ASCII.GetBytes("<</Type/Pages/Count " + kids.Count + "/Kids[" + string.Join(" ", kids.Select(k => k + " 0 R")) + "]>>");
            using (var o = new MemoryStream())
            {
                Action<string> w = s => { var d = Encoding.ASCII.GetBytes(s); o.Write(d, 0, d.Length); }; w("%PDF-1.7\n%"); o.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 10 }, 0, 5); var off = new List<long>();
                for (int i = 0; i < body.Count; i++) { off.Add(o.Position); w((i + 1) + " 0 obj\n"); o.Write(body[i], 0, body[i].Length); w("\nendobj\n"); }
                long xref = o.Position; w("xref\n0 " + (body.Count + 1) + "\n0000000000 65535 f \n" + string.Concat(off.Select(x => x.ToString("0000000000") + " 00000 n \n")) + "trailer\n<</Size " + (body.Count + 1) + "/Root 1 0 R/Info " + info + " 0 R>>\nstartxref\n" + xref + "\n%%EOF\n"); File.WriteAllBytes(path, o.ToArray());
            }
        }
    }

    public static class ReportPdf
    {
        const int Ink = 0x14212A, Mut = 0x55656E, Cy = 0x00566E, Rule = 0xC9D6DC, Tint = 0xF1F6F8;
        static int Col(Sev s) { return s == Sev.Crit ? 0xB52508 : s == Sev.Warn ? 0xA85A00 : s == Sev.Info ? 0x455A64 : Cy; }

        /// <param name="full">Inclui as evidências de cada conclusão e as tabelas técnicas do modo avançado.</param>
        public static void Save(Report r, string path, bool full)
        {
            var d = new PdfDoc(); var reg = d.AddFont("Segoe UI", FontWeights.Normal); var bold = d.AddFont("Segoe UI", FontWeights.SemiBold); var light = d.AddFont("Segoe UI", FontWeights.Light); var mono = d.AddFont("Consolas", FontWeights.Normal);
            double x0 = PdfDoc.M, w = PdfDoc.W - 2 * PdfDoc.M; d.NewPage();
            Action<string, PdfDoc.Font, double, int, double> para = (s, f, size, color, after) => { foreach (var l in PdfDoc.Wrap(size, w, new PdfDoc.Run(f, s))) { d.Room(size * 1.4); d.Line(l, size, color, x0, d.Y, size * 1.4); d.Y += size * 1.4; } d.Y += after; };
            Action<string> h2 = s => { d.Y += 14; d.Room(80); para(s, light, 16, Cy, 4); };

            // Cabeçalho
            double tx = x0; foreach (char c in "NETGRID") { d.Text(light, 13, Cy, tx, d.Y + 12, c.ToString()); tx += light.Width(c.ToString(), 13) + 5; }
            string who = string.Join(" · ", new[] { r.Source != null ? "Captura: " + r.Source + ", computador " + r.Link.Ip : string.IsNullOrWhiteSpace(r.Client) ? null : "Cliente: " + r.Client, string.IsNullOrWhiteSpace(r.Technician) ? null : "Técnico: " + r.Technician, r.Start.ToLocalTime().ToString("dd/MM/yyyy HH:mm") }.Where(x => x != null));
            var wl = PdfDoc.Wrap(9, w - 150, new PdfDoc.Run(reg, who)); foreach (var l in wl) { double lw = l.Sum(z => z.F.Width(z.S, 9)); d.Line(l, 9, Mut, x0 + w - lw, d.Y, 14); d.Y += 14; }
            d.Y += 8; d.Rect(x0, d.Y, w, .7, Rule); d.Y += 20;
            para(Diagnosis.Headline(r), light, 22, Col(r.Worst), 2); para(Diagnosis.Summary(r), reg, 11.5, Ink, 14);

            // Caminho da conexão
            double cw = w / Technical.Path.Length; if (r.Source == null) d.Room(60); for (int i = 0; i < Technical.Path.Length && r.Source == null; i++)
            {
                var hop = Technical.Path[i].Item1; var s = Diagnosis.HopState(r, hop); double cx = x0 + cw * (i + .5); if (i > 0) d.Rect(cx - cw + 7, d.Y + 7, cw - 14, 1.4, Col(s)); d.Ring(cx, d.Y + 7.7, 6, Col(s));
                string n = Technical.HopName(r, hop), t = Technical.HopText(s); d.Text(bold, 10, Ink, cx - bold.Width(n, 10) / 2, d.Y + 29, n); d.Text(reg, 9, Col(s), cx - reg.Width(t, 9) / 2, d.Y + 41, t);
            }
            if (r.Source == null) { d.Y += 56; d.Rect(x0, d.Y, w, .7, Rule); d.Y += 10; } var mt = Technical.Metrics(r); cw = w / mt.Count;
            for (int i = 0; i < mt.Count; i++) { double x = x0 + cw * i; d.Text(reg, 8.5, Mut, x, d.Y + 9, mt[i][0]); d.Text(light, 21, Ink, x, d.Y + 31, mt[i][1]); d.Text(reg, 9.5, Mut, x + light.Width(mt[i][1], 21) + 4, d.Y + 31, mt[i][2]); }
            d.Y += 42; d.Rect(x0, d.Y, w, .7, Rule); d.Y += 6;

            // Problemas: cada cartão fica inteiro na página; os que não cabem nem em uma página vazia são divididos.
            if (r.Findings.Count > 0) h2("O que foi encontrado");
            foreach (var f in r.Findings)
            {
                var ls = new List<Tuple<List<PdfDoc.Run>, double, int, double>>(); Action<double, int, double, PdfDoc.Run[]> put = (size, color, gap, runs) => { bool first = true; foreach (var l in PdfDoc.Wrap(size, w - 28, runs)) { ls.Add(Tuple.Create(l, size, color, first ? gap : 0)); first = false; } };
                put(9, Col(f.Severity), 0, new[] { new PdfDoc.Run(reg, Technical.SevText(f.Severity)) }); put(13, Ink, 0, new[] { new PdfDoc.Run(bold, f.Title) }); put(10.5, Ink, 3, new[] { new PdfDoc.Run(reg, f.What) });
                put(10.5, Ink, 4, new[] { new PdfDoc.Run(bold, "O que isso causa:"), new PdfDoc.Run(reg, f.Effect) }); put(10.5, Ink, 4, new[] { new PdfDoc.Run(bold, "O que fazer:"), new PdfDoc.Run(reg, f.Fix) });
                if (full) put(8.5, Mut, 6, new[] { new PdfDoc.Run(mono, "Confiança " + f.Confidence + string.Concat(f.Evidence.Select(e => "\n" + e))) });
                d.Room(20 + ls.Sum(l => l.Item2 * 1.42 + l.Item4)); int k = 0;
                while (k < ls.Count)
                {
                    int from = k; double top = d.Y, hgt = 20; while (k < ls.Count && (k == from || top + hgt + ls[k].Item2 * 1.42 + ls[k].Item4 <= PdfDoc.Bottom)) { hgt += ls[k].Item2 * 1.42 + ls[k].Item4; k++; }
                    d.Rect(x0, top, w, hgt, Tint); d.Rect(x0, top, 2.6, hgt, Col(f.Severity)); d.Y = top + 10; for (int i = from; i < k; i++) { d.Y += ls[i].Item4; double ld = ls[i].Item2 * 1.42; d.Line(ls[i].Item1, ls[i].Item2, ls[i].Item3, x0 + 15, d.Y, ld); d.Y += ld; }
                    d.Y = top + hgt + 9; if (k < ls.Count) d.NewPage();
                }
            }

            if (r.Source == null) { h2("Jogos online"); Table(d, reg, reg, 10, new[] { "Serviço", "Situação", "Resposta" }, r.Services.Select(s => new[] { s.Name, s.Status, s.BestMs > 0 ? Util.Ms(s.BestMs) : "—" }).ToList(), x0, w, true);
            if (r.Regions.Count > 0) { d.Y += 5; para("Ping estimado para partidas: " + string.Join(" · ", r.Regions.Select(x => x.Role + " " + (x.Ok ? Util.Ms(x.TcpMs) : "sem resposta"))), reg, 9, Mut, 0); }
            var pc = Technical.MachineRows(r); d.Room(60 + pc.Count * 23); h2("Computador"); Table(d, reg, reg, 10, null, pc, x0, w, false); }
            if (full)
            {
                d.NewPage(); para("Detalhes técnicos", light, 20, Cy, 2);
                foreach (var s in Technical.Sections(r)) { d.Y += 12; d.Room(74); para(s.Title, bold, 11.5, Cy, 1); if (s.Note != null) para(s.Note, reg, 9, Mut, 2); if (s.Rows.Count > 0) Table(d, mono, reg, 8, s.Head, s.Rows, x0, w, false); }
            }
            string foot = "NetGrid " + r.Version + " · " + (r.Source != null ? "captura" : "teste") + " de " + r.DurationSec.ToString("0") + " s. Os resultados valem para o momento " + (r.Source != null ? "da captura." : "do teste.");
            for (int i = 0; i < d.Pages.Count; i++) { d.On(i); string n = (i + 1) + " de " + d.Pages.Count; d.Text(reg, 8, Mut, x0, PdfDoc.H - 28, foot); d.Text(reg, 8, Mut, x0 + w - reg.Width(n, 8), PdfDoc.H - 28, n); }
            d.Save(path, (r.Source != null ? "Análise de captura " : "Diagnóstico de rede ") + (string.IsNullOrWhiteSpace(r.Client) ? r.Machine.Name : r.Client), string.IsNullOrWhiteSpace(r.Technician) ? "NetGrid" : r.Technician);
        }

        /// <summary>Colunas estreitas ficam com o tamanho do conteúdo; as largas dividem o que sobra. O cabeçalho se repete a cada página.</summary>
        static void Table(PdfDoc d, PdfDoc.Font f, PdfDoc.Font hf, double size, string[] head, List<string[]> rows, double x0, double w, bool status)
        {
            if (rows.Count == 0) return; const double gap = 12; int n = head != null ? head.Length : rows[0].Length; var nat = new double[n]; var cw = new double[n];
            for (int i = 0; i < n; i++) nat[i] = Math.Max(head == null ? 0 : hf.Width(head[i], size), rows.Max(r => i < r.Length ? f.Width(r[i] ?? "", size) : 0)) + gap;
            double left = w; int open = n; foreach (int i in Enumerable.Range(0, n).OrderBy(i => nat[i])) { cw[i] = Math.Min(nat[i], left / open); left -= cw[i]; open--; }
            if (left > 0) for (int i = 0; i < n; i++) cw[i] += left * (head == null ? (i == n - 1 ? 1 : 0) : 1.0 / n);
            double ld = size * 1.38; Action<string[], bool> row = null; row = (r, h) =>
            {
                var c = Enumerable.Range(0, n).Select(i => PdfDoc.Wrap(size, cw[i] - gap, new PdfDoc.Run(h ? hf : f, i < r.Length ? r[i] : ""))).ToList(); double hgt = c.Max(x => x.Count) * ld + 7;
                if (d.Y + hgt + (h ? 24 : 0) > PdfDoc.Bottom && d.Y > PdfDoc.M) { d.NewPage(); if (!h && head != null) row(head, true); }
                double x = x0; for (int i = 0; i < n; i++) { int col = h || (head == null && i == 0) ? Mut : status && i == 1 ? Col(r[1] == "Conectado" ? Sev.Ok : r[1] == "Parcial" ? Sev.Info : Sev.Warn) : Ink; for (int k = 0; k < c[i].Count; k++) d.Line(c[i][k], size, col, x, d.Y + 3 + k * ld, ld); x += cw[i]; }
                d.Y += hgt; d.Rect(x0, d.Y - .5, w, .5, Rule);
            };
            if (head != null) row(head, true); foreach (var r in rows) row(r, false);
        }
    }
}
