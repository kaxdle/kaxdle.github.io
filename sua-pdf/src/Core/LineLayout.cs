using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>What the user wants done with a line or a shape. Unset members leave that aspect alone.</summary>
    public sealed class LineChange
    {
        public string Text;

        /// <summary>Another picture instead of the one that is there.</summary>
        public Picture Picture;

        /// <summary>That picture is the same one in other colours, so it goes exactly where the old one is.</summary>
        public bool SamePlace;

        /// <summary>Where else it goes, from the unit square to the page and after everything else that is done; null puts it into the old one's place.</summary>
        public Matrix? Place;

        /// <summary>Move, rotation or stretching in page space.</summary>
        public Matrix Move = Matrix.Identity;

        /// <summary>Change of the font size, seen from the edge that stays in place.</summary>
        public double Scale = 1;

        /// <summary>An installed font for the whole line ...</summary>
        public FontFace Font;

        /// <summary>... or one that is already in the document, usually taken from another line. Spacing becomes natural.</summary>
        public DocFont Own;

        /// <summary>0xRRGGBB, or -1 to keep the colour.</summary>
        public int Color = -1;

        /// <summary>Opacity 0..1, or -1 to keep it.</summary>
        public double Alpha = -1;

        /// <summary>What stays in place when the text becomes longer or shorter.</summary>
        public Edge Keep = Edge.Auto;

        /// <summary>Squeeze a text that became longer into the width it had before.</summary>
        public bool FitWidth;

        /// <summary>Give every character its natural distance again, for lines that other programs tore apart.</summary>
        public bool Respace;

        /// <summary>Paint the line after everything else on the page.</summary>
        public bool ToFront;

        /// <summary>
        /// Gives a line the look of another one, and its place too when it is only slightly out of line:
        /// the way to repair text that another program has set in a different font.
        /// </summary>
        /// <param name="from">Page of the line to copy from; it may be another one.</param>
        public void TakeFormat(PageModel m, TextLine line, PageModel from, TextLine like)
        {
            Edge edge = Alignment.Guess(from, like);
            Text = Text ?? line.Text;
            Own = from.FontOf(like.First);
            Font = null;
            Scale = like.Size / line.Size;
            Color = like.Color.Argb & 0xFFFFFF;
            Alpha = like.First.State.FillAlpha * like.First.State.GroupAlpha;
            Keep = edge == Edge.Both ? Edge.Start : edge;
            Move = Matrix.Identity;
            if (like.U.Dot(line.U) < 0.9998) return;
            PointD by = Snapping.Adjust(m, line, new PointD(0, 0), 1.2 * like.Size, 0.35 * like.Size, Keep, null);
            Move = Matrix.Translate(by.X, by.Y);
        }

        public bool IsEmpty
        {
            get { return Text == null && Picture == null && Move.IsIdentity && Scale == 1 && Font == null && Own == null && Color < 0 && Alpha < 0 && !ToFront && !Respace; }
        }
    }

    /// <summary>One glyph of the edited line at its new place.</summary>
    internal struct Placed
    {
        /// <summary>Operator that supplies font size, spacing, colour and painting position.</summary>
        public TextOp Op;

        /// <summary>Glyph of the operator's own font, or of <see cref="Own"/> when set ...</summary>
        public FontChar Char;

        /// <summary>Another font that was already in the document.</summary>
        public DocFont Own;

        /// <summary>... or of a system font added to the document.</summary>
        public EmbeddedFont Font;
        public int Gid;

        /// <summary>Start along the line in page units.</summary>
        public double S;

        /// <summary>Visible width in page units.</summary>
        public double Width;

        /// <summary>Which word of the line this belongs to, counted from 0.</summary>
        public int Word;
        public bool Blank;
    }

    /// <summary>
    /// Lays an edited line out again. Unchanged characters keep their exact glyphs and spacing;
    /// typed characters use the original font when it has them and a matching system font when not.
    /// </summary>
    internal sealed class LineLayout
    {
        private struct Unit
        {
            /// <summary>Cluster of the original line, or -1 for typed text.</summary>
            public int Old;
            public string Text;
            public FontFace Face;
            public DocFont Own;
            public TextOp Style;
        }

        private readonly PageModel model;
        private readonly TextLine line;
        private readonly LineChange change;
        private readonly FontLibrary library;
        private readonly EmbeddedFonts embedded;
        private readonly List<string> notes;
        private readonly Dictionary<string, string> borrowed = new Dictionary<string, string>();
        private readonly bool respaced;
        private readonly DocFont wanted;
        private readonly Edge keep;
        public readonly List<Placed> Glyphs = new List<Placed>();

        /// <summary>Extra horizontal scaling, below 1 when the text was squeezed.</summary>
        public double Squeeze = 1;

        /// <summary>The words of the line are only set apart, without a character between them.</summary>
        private readonly bool spaceless;

        /// <summary>Smallest gap that still reads as a space, in page units.</summary>
        private double narrow;

        public LineLayout(PageModel model, TextLine line, LineChange change, Edge keep, FontLibrary library, EmbeddedFonts embedded, List<string> notes)
        {
            this.model = model;
            this.line = line;
            this.change = change;
            this.keep = keep;
            this.library = library;
            this.embedded = embedded;
            this.notes = notes;
            if (change.Own != null && change.Own.Font.Vertical == line.Vertical) wanted = change.Own;
            respaced = change.Respace || wanted != null;
            bool gaps = line.Clusters.Exists(c => c.IsGap), blanks = line.Clusters.Exists(c => !c.IsGap && c.Text == " ");
            spaceless = gaps && !blanks;
            narrow = line.Em * (!gaps ? 0.14 : blanks ? 0.21 : 0.17);
            List<Unit> units = BuildUnits();
            ChooseFonts(units);
            foreach (KeyValuePair<string, string> p in borrowed) Note(p.Key.Replace("\0", Few(p.Value)));
            Place(units);
        }

        /// <summary>Single line, composed characters, no control characters.</summary>
        public static string Clean(string s)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsSurrogatePair(s, i)) sb.Append(c).Append(s[++i]);
                else if (c == '\u00A0' || c == '\t' || c == '\n') sb.Append(' ');
                else if (c >= 32 && c != 127 && !char.IsSurrogate(c)) sb.Append(c);
            }
            return Unicode.Compose(sb.ToString());
        }

        /// <summary>Splits text into code points, the units fonts map to glyphs.</summary>
        public static IEnumerable<string> Characters(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                int n = char.IsSurrogatePair(s, i) ? 2 : 1;
                yield return s.Substring(i, n);
                i += n - 1;
            }
        }

        private List<Unit> BuildUnits()
        {
            List<Cluster> cl = line.Clusters;
            int n = cl.Count, p = 0, q = n, pos = 0;
            string text = change.Text == null ? line.Text : Clean(change.Text);
            int end = text.Length;
            while (p < n && string.CompareOrdinal(text, pos, cl[p].Text, 0, cl[p].Text.Length) == 0) pos += cl[p++].Text.Length;
            while (q > p)
            {
                string t = cl[q - 1].Text;
                if (end - t.Length < pos || string.CompareOrdinal(text, end - t.Length, t, 0, t.Length) != 0) break;
                end -= t.Length;
                q--;
            }

            List<Unit> units = new List<Unit>();
            for (int i = 0; i < p; i++) units.Add(Old(i));
            TextOp style = StyleFor(p, q);
            foreach (string ch in Characters(text.Substring(pos, end - pos))) units.Add(new Unit { Old = -1, Text = ch, Style = style });
            for (int i = q; i < n; i++) units.Add(Old(i));
            return units;
        }

        private Unit Old(int i)
        {
            Cluster c = line.Clusters[i];
            return new Unit { Old = line.IsBroken(i) ? -1 : i, Text = c.Text, Style = c.IsGap ? StyleFor(i, i) : line.Glyphs[c.First].Op };
        }

        /// <summary>Typed text looks like what it replaces, else like the text before it.</summary>
        private TextOp StyleFor(int from, int to)
        {
            for (int i = from; i < to; i++)
                if (IsInk(i)) return OpOf(i);
            int before = from - 1, after = to;
            while (before >= 0 && !IsInk(before)) before--;
            while (after < line.Clusters.Count && !IsInk(after)) after++;
            if (after == line.Clusters.Count) return before < 0 ? line.First : OpOf(before);
            if (before < 0) return OpOf(after);
            // Behind a space, the space tells which side the new text belongs to. A space alone proves
            // nothing: at the end of a line it often comes from some other font.
            bool space = from - 1 > before && !line.Clusters[from - 1].IsGap;
            return space && SameLook(OpOf(from - 1), OpOf(after)) && !SameLook(OpOf(from - 1), OpOf(before)) ? OpOf(after) : OpOf(before);
        }

        private bool IsInk(int cluster) { return !line.Clusters[cluster].IsGap && line.Clusters[cluster].Text != " "; }

        private TextOp OpOf(int cluster) { return line.Glyphs[line.Clusters[cluster].First].Op; }

        private static bool SameLook(TextOp a, TextOp b)
        {
            return a.State.Font == b.State.Font && Math.Abs(a.State.FontSize - b.State.FontSize) < 1e-6 && a.State.Fill.Argb == b.State.Fill.Argb;
        }

        private static bool IsPlaceholder(string s) { return s.Length == 1 && PdfFont.IsPlaceholder(s[0]); }

        private void ChooseFonts(List<Unit> units)
        {
            // Replacement fonts are written for horizontal text only.
            if (change.Font != null && !line.Vertical)
            {
                for (int i = units.Count - 1; i >= 0; i--)
                {
                    Unit u = units[i];
                    if (IsOldGap(u) || IsPlaceholder(u.Text)) continue;
                    FontFace face = change.Font.Has(u.Text) ? change.Font : library.FindSimilar(u.Style.State.Font, u.Text);
                    if (face == null) continue;
                    if (face != change.Font) Borrow(change.Font + " thiếu “\0”, chỗ này dùng " + face, u.Text);
                    Retype(units, i, face);
                }
                return;
            }
            if (respaced)
                for (int i = units.Count - 1; i >= 0; i--) Loosen(units, i);

            // Words that need a font from outside the document, last one first.
            List<int[]> lacking = new List<int[]>(), typed = new List<int[]>();
            int letters = 0, without = 0;
            for (int to = units.Count; to > 0;)
            {
                if (units[to - 1].Text == " ")
                {
                    to--;
                    continue;
                }
                int from = to, fresh = 0, missing = 0;
                for (; from > 0 && units[from - 1].Text != " "; from--)
                {
                    Unit u = units[from - 1];
                    if (u.Old >= 0) continue;
                    fresh++;
                    if (!FindInDocument(ref u)) missing++;
                    units[from - 1] = u;
                }
                if (fresh > 0) typed.Add(new[] { from, to });
                if (missing > 0) lacking.Add(new[] { from, to });
                letters += fresh;
                if (missing > 0) without += fresh;
                to = from;
            }
            // When most of the typed text needs another font, all of it gets that font instead of a patchwork.
            foreach (int[] w in without * 2 > letters ? typed : lacking) Replace(units, w[0], w[1]);
        }

        private bool IsOldGap(Unit u) { return u.Old >= 0 && line.Clusters[u.Old].IsGap; }

        /// <summary>The font whose look the text is supposed to have.</summary>
        private PdfFont Wanted(Unit u) { return wanted != null ? wanted.Font : u.Style.State.Font; }

        /// <summary>Glyphs for a character in the font of the text it is typed into; null when that has none.</summary>
        private FontChar[] InPlace(Unit u) { return model.FontOf(u.Style).Encode(u.Text); }

        /// <summary>Frees a character of the original line from its old place and, if asked, its old font.</summary>
        private void Loosen(List<Unit> units, int i)
        {
            Unit u = units[i];
            if (u.Old < 0 || IsPlaceholder(u.Text)) return;
            if (IsOldGap(u) || (wanted != null ? wanted.Encode(u.Text) : InPlace(u)) != null)
            {
                u.Old = -1;
                units[i] = u;
            }
            else if (wanted != null) Retype(units, i, null);
        }

        /// <summary>Looks for a typed character in the fonts the document brought along.</summary>
        private bool FindInDocument(ref Unit u)
        {
            PdfFont font = Wanted(u);
            if (wanted != null ? Offers(wanted, ref u) : InPlace(u) != null) return true;
            foreach (DocFont f in model.Sisters(font))
                if (Offers(f, ref u)) return true;
            // Letters of one word should share a typeface; symbols and ideographs come from another one anyway.
            if (u.Text[0] < '\u2000' || !PageModel.Replaceable(font)) return false;
            foreach (TextOp t in line.Ops())
                if (t.State.Font.Bold == font.Bold && t.State.Font.Italic == font.Italic && PageModel.Replaceable(t.State.Font) && Offers(model.FontOf(t), ref u)) return true;
            return false;
        }

        private static bool Offers(DocFont f, ref Unit u)
        {
            if (f.Encode(u.Text) == null) return false;
            u.Own = f;
            return true;
        }

        /// <summary>Turns a unit into typed text of another font. Ligatures come apart into their letters.</summary>
        private static void Retype(List<Unit> units, int i, FontFace face)
        {
            Unit u = units[i];
            units.RemoveAt(i);
            foreach (string ch in Characters(u.Text)) units.Insert(i++, new Unit { Old = -1, Text = ch, Face = face, Style = u.Style });
        }

        /// <summary>Gives a word, or just its missing characters, an installed font.</summary>
        private void Replace(List<Unit> units, int from, int to)
        {
            PdfFont font = null;
            StringBuilder word = new StringBuilder(), missing = new StringBuilder();
            for (int i = from; i < to; i++)
            {
                Unit u = units[i];
                if (!IsPlaceholder(u.Text)) word.Append(u.Text);
                if (u.Old >= 0) continue;
                font = Wanted(u);
                if (Lacks(u)) missing.Append(u.Text);
            }
            string all = word.ToString(), needed = missing.ToString();
            FontFace same = line.Vertical ? null : library.FindSame(font);
            // The very same typeface is installed: fill in just the missing glyphs, nobody can tell.
            bool exact = same != null && same.Has(needed);
            FontFace face = exact ? same : line.Vertical ? null : library.FindSimilar(font, all) ?? library.FindSimilar(font, needed);
            if (face == null) Borrow("Máy không có font nào chứa “\0”, ký tự này bị bỏ qua", needed);
            else if (!exact && needed.Length > 0) Borrow((font.Name.Length > 0 ? "Font gốc " + font.Name : "Font gốc") + " thiếu “\0”, chỗ này dùng " + face, needed);
            for (int i = to - 1; face != null && i >= from; i--)
            {
                Unit u = units[i];
                // A word mixing two typefaces looks broken, so without the exact font the whole word changes.
                if (exact ? u.Old < 0 && Lacks(u) : !IsPlaceholder(u.Text) && face.Has(u.Text)) Retype(units, i, face);
            }
        }

        /// <summary>True for a typed character that no font of the document can show.</summary>
        private bool Lacks(Unit u) { return u.Own == null && (wanted != null || InPlace(u) == null); }

        private void Note(string s)
        {
            if (!notes.Contains(s)) notes.Add(s);
        }

        /// <summary>Remembers characters about which the same is to be said, with a zero character for them. Comes from the end of the line.</summary>
        private void Borrow(string saying, string characters)
        {
            string later;
            borrowed.TryGetValue(saying, out later);
            StringBuilder once = new StringBuilder();
            foreach (string c in Characters(characters + later))
                if (once.ToString().IndexOf(c, StringComparison.Ordinal) < 0) once.Append(c);
            borrowed[saying] = once.ToString();
        }

        private static string Few(string s)
        {
            List<string> all = new List<string>(Characters(s));
            string few = string.Join(" ", all.GetRange(0, Math.Min(12, all.Count)).ToArray());
            return all.Count > 12 ? few + " …" : few;
        }

        // ---------------------------------------------------------------- positions

        private double NextOf(int cluster)
        {
            Cluster c = line.Clusters[cluster];
            return c.IsGap ? c.S1 : line.Glyphs[c.First + c.Count - 1].Next;
        }

        /// <summary>
        /// Spacing the line uses on top of the font's own: between letters (a stretched heading) and
        /// between words (justified text). Typed text gets the same, or it would stick out.
        /// </summary>
        private void Measure(out double letter, out double word)
        {
            List<double> letters = new List<double>(), words = new List<double>();
            for (int i = 0; i + 1 < line.Clusters.Count; i++)
            {
                if (!IsVisible(i)) continue;
                if (IsVisible(i + 1))
                {
                    // Dots that lead to a page number are spread out on their own.
                    if (!IsLeader(i) || !IsLeader(i + 1)) letters.Add(line.Clusters[i + 1].S0 - NextOf(i));
                }
                else if (i + 2 < line.Clusters.Count && IsVisible(i + 2)) words.Add(line.Clusters[i + 2].S0 - NextOf(i));
            }
            letter = letters.Count < 4 ? 0 : Median(letters);
            if (Math.Abs(letter) < 0.005 * line.Em || letter > 0.6 * line.Em || letter < -0.2 * line.Em) letter = 0;
            word = words.Count == 0 ? double.NaN : Median(words);
            // One or two gaps as wide as this stand behind a number or a bullet, not between words.
            if (word > 0.6 * line.Em && words.Count < 3) word = double.NaN;
        }

        private bool IsVisible(int cluster) { return line.Clusters[cluster].Text != " "; }

        private bool IsLeader(int cluster) { return ".·…_-".IndexOf(line.Clusters[cluster].Text, StringComparison.Ordinal) >= 0; }

        private static double Median(List<double> v)
        {
            v.Sort();
            return v[(v.Count - 1) / 2];
        }

        /// <summary>Page units per text space unit along the writing direction, signed.</summary>
        public static double UnitScale(TextOp t)
        {
            GState s = t.State;
            Matrix m = t.ToPage;
            return s.Font.Vertical ? Math.Sign(s.FontSize) * m.ApplyVector(0, 1).Length : Math.Sign(s.FontSize * s.Th) * m.ApplyVector(1, 0).Length;
        }

        private void Place(List<Unit> units)
        {
            if (line.Clusters.Count == 0) return;
            double letter = 0, space = double.NaN;
            if (!respaced) Measure(out letter, out space);
            narrow += Math.Max(0, letter);
            if (change.Font != null)
            {
                // Small differences belong to the old font, not to the design.
                if (letter < 0.03 * line.Em) letter = 0;
                space = double.NaN;
            }

            double pen = line.Clusters[0].S0, shift = 0;
            int lastOld = -1, word = 0;
            bool typed = false, afterSpace = false, afterInk = false, started = false;
            for (int k = 0; k < units.Count; k++)
            {
                Unit u = units[k];
                bool blank = u.Text == " ", behindSpace = afterSpace;
                if (!blank && afterSpace && started) word++;
                if (!blank) started = true;
                afterSpace = blank;
                if (u.Old >= 0)
                {
                    Cluster c = line.Clusters[u.Old];
                    if (typed || lastOld != u.Old - 1)
                    {
                        double kern = !typed || blank ? (u.Old > 0 ? c.S0 - NextOf(u.Old - 1) : 0) : behindSpace ? 0 : letter;
                        if (Math.Abs(kern) > 0.6 * line.Em) kern = 0;
                        shift = pen + kern - c.S0;
                    }
                    for (int i = c.First; i < c.First + c.Count; i++)
                    {
                        LineGlyph g = line.Glyphs[i];
                        Glyphs.Add(new Placed { Op = g.Op, Char = g.Char, S = g.S0 + shift, Width = g.S1 - g.S0, Word = word, Blank = blank });
                    }
                    pen = NextOf(u.Old) + shift;
                    lastOld = u.Old;
                    typed = false;
                    afterInk = !blank;
                    continue;
                }

                if (double.IsNaN(space) ? afterInk || (behindSpace && typed) : afterInk && !blank) pen += letter;
                else if (!blank && behindSpace && !typed && !respaced && lastOld >= 0 && lastOld + 1 < line.Clusters.Count)
                {
                    // Behind an old space, start where the old word did.
                    double kern = line.Clusters[lastOld + 1].S0 - NextOf(lastOld);
                    if (Math.Abs(kern) <= 0.6 * line.Em) pen += kern;
                }
                typed = true;
                double before = pen;
                pen = Type(u, pen, word);
                if (blank && !double.IsNaN(space)) pen = before + space;
                if (blank && spaceless && k > 0 && k + 1 < units.Count && units[k - 1].Text != " " && units[k + 1].Text != " ")
                {
                    // One real space among mere gaps would make the others look like loose letters, so this is a gap as well.
                    if (Glyphs.Count > 0 && Glyphs[Glyphs.Count - 1].Blank) Glyphs.RemoveAt(Glyphs.Count - 1);
                    pen = before + Math.Max(narrow, Math.Min(pen - before, 0.95 * line.Em));
                }
                afterInk = !blank;
            }
            Align(word);
        }

        /// <summary>Adds a typed character and returns where the next one starts.</summary>
        private double Type(Unit u, double pen, int word)
        {
            GState s = u.Style.State;
            bool blank = u.Text == " ";
            double gap = s.Tc + (blank ? s.Tw : 0);
            if (u.Face != null)
            {
                EmbeddedFont f = embedded.Get(u.Face);
                int gid = f.Glyph(u.Text);
                if (gid != 0)
                {
                    embedded.Use(f, gid, u.Text);
                    return Put(new Placed { Op = u.Style, Font = f, Gid = gid, Word = word, Blank = blank }, pen, f.Width(gid) * s.FontSize * s.Font.EmScale * s.Th, gap);
                }
            }
            FontChar[] codes = u.Own == null ? InPlace(u) : u.Own.Encode(u.Text);
            // Without a space glyph, leave a gap of the usual width.
            if (codes == null) return blank ? pen + 0.25 * line.Em : pen;
            foreach (FontChar c in codes)
                pen = Put(new Placed { Op = u.Style, Char = c, Own = u.Own, Word = word, Blank = blank }, pen, s.Font.Vertical ? -c.AdvanceY * s.FontSize : c.Width * (u.Own == null ? s.FontSize : PageEditor.OwnSize(u.Style, u.Own)) * s.Th, gap);
            return pen;
        }

        /// <summary>Adds a glyph and returns where the next one starts. Width and gap are in text space.</summary>
        private double Put(Placed p, double pen, double width, double gap)
        {
            GState s = p.Op.State;
            double unit = UnitScale(p.Op);
            p.S = pen;
            p.Width = width * unit;
            Glyphs.Add(p);
            return pen + (width + (s.Font.Vertical ? -gap : gap * s.Th)) * unit;
        }

        /// <summary>Moves the finished text so that the edge the line was aligned to stays where it was.</summary>
        private void Align(int gaps)
        {
            double a, b, s0 = double.MaxValue, s1 = double.MinValue;
            foreach (Placed p in Glyphs)
            {
                if (p.Blank) continue;
                s0 = Math.Min(s0, p.S);
                s1 = Math.Max(s1, p.S + p.Width);
            }
            if (s1 < s0 || !line.Ink(out a, out b) || b <= a) return;
            double room = (b - a) / change.Scale, extra = room - (s1 - s0);
            if (Math.Abs(extra) < 1e-4 * line.Em && Math.Abs(s0 - a) < 1e-4 * line.Em) return;

            if (keep == Edge.Both && gaps > 0)
            {
                double[] between = Gaps(gaps), share = new double[gaps], moved = new double[gaps + 1];
                double gap = 0, spare = 0;
                foreach (double g in between)
                {
                    gap += g / gaps;
                    spare += Math.Max(0, g - narrow);
                }
                if (extra > 0)
                {
                    // A gap that was wide before, like the one between two sentences, stops at a limit and leaves the rest to the
                    // others, so that the line does not fall into two.
                    if (gap + extra / gaps <= Math.Max(line.Em, 1.5 * gap)) share = Distribute(Array.ConvertAll(between, g => Math.Max(0, 0.95 * line.Em - g)), extra);
                }
                else
                {
                    // A little squeeze goes unnoticed; more than that only when asked for.
                    double fit = spare >= -extra ? 1 : room / (s1 - s0 - spare);
                    if (fit >= 0.93 || change.FitWidth)
                    {
                        Squeeze = fit;
                        share = Array.ConvertAll(Distribute(Array.ConvertAll(between, g => Math.Max(0, g - narrow)), Math.Min(spare, -extra)), x => -x);
                    }
                }
                for (int i = 0; i < gaps; i++) moved[i + 1] = moved[i] + share[i];
                Transform(p => a + (p.S + moved[p.Word] - s0) * Squeeze);
                return;
            }
            if (extra < 0 && change.FitWidth)
            {
                Squeeze = room / (s1 - s0);
                double from = keep == Edge.End ? b - room : keep == Edge.Center ? (a + b - room) / 2 : a;
                Transform(p => from + (p.S - s0) * Squeeze);
                return;
            }
            // The user may indent a line with spaces; then its start is meant to move.
            bool sameIndent = change.Text == null || Indent(LineLayout.Clean(change.Text)) == Indent(line.Text);
            double by = keep == Edge.End ? b - s1 : keep == Edge.Center ? (a + b - s0 - s1) / 2 : sameIndent ? a - s0 : 0;
            if (by != 0) Transform(p => p.S + by);
        }

        private static int Indent(string s) { return s.Length - s.TrimStart(' ').Length; }

        private void Transform(Func<Placed, double> position)
        {
            for (int i = 0; i < Glyphs.Count; i++)
            {
                Placed p = Glyphs[i];
                p.S = position(p);
                Glyphs[i] = p;
            }
        }

        /// <summary>Distance in front of every word but the first, as laid out.</summary>
        private double[] Gaps(int count)
        {
            double[] r = new double[count];
            double end = double.NaN;
            int word = 0;
            foreach (Placed p in Glyphs)
            {
                if (p.Blank) continue;
                if (p.Word != word)
                {
                    r[p.Word - 1] = p.S - end;
                    word = p.Word;
                }
                end = p.S + p.Width;
            }
            return r;
        }

        /// <summary>Divides an amount equally, but gives nobody more than there is room for. What nobody has room for is shared as well.</summary>
        private static double[] Distribute(double[] rooms, double amount)
        {
            double[] sorted = (double[])rooms.Clone();
            Array.Sort(sorted);
            int n = 0, all = rooms.Length;
            while (n < all && sorted[n] * (all - n) < amount) amount -= sorted[n++];
            return Array.ConvertAll(rooms, r => n == all ? r + amount / all : Math.Min(r, amount / (all - n)));
        }
    }
}
