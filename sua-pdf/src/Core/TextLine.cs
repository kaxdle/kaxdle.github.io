using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>One glyph placed on a line. S values run along the line in page units from its origin.</summary>
    public struct LineGlyph
    {
        public TextOp Op;
        public int Index;

        /// <summary>
        /// Start, visible end, and where the next glyph would naturally begin; behind an accent that is drawn back over its
        /// letter, that is where the letter ends.
        /// </summary>
        public double S0, S1, Next;

        public FontChar Char { get { return Op.Glyphs[Index].Char; } }
    }

    /// <summary>The smallest unit the user edits: a character with its accents, a ligature, or a gap read as a space.</summary>
    public struct Cluster
    {
        public string Text;

        /// <summary>Glyphs First .. First+Count-1 of the line; a gap has none.</summary>
        public int First, Count;
        public double S0, S1;
        public bool IsGap { get { return Count == 0; } }
    }

    /// <summary>Glyphs that read as one straight line of text, at any angle.</summary>
    public sealed class TextLine
    {
        public Container Container;
        public readonly List<LineGlyph> Glyphs = new List<LineGlyph>();
        public readonly List<Cluster> Clusters = new List<Cluster>();

        /// <summary>Start of the baseline in page space.</summary>
        public PointD Origin;

        /// <summary>Unit vector along the text and unit vector perpendicular to it.</summary>
        public PointD U, N;

        /// <summary>Moves one unit away from the baseline; differs from N for slanted text.</summary>
        public PointD Up;

        /// <summary>Font height and em width in page units.</summary>
        public double Size, Em;
        public double Start, End, Ascent, Descent;
        public string Text = "";
        public bool Hidden, Covered, Invisible, Vertical;
        public int CoveredGlyphs;
        public int Z;

        /// <summary>The same text drawn again in (nearly) the same place, e.g. fake bold or a shadow.</summary>
        public readonly List<TextLine> Twins = new List<TextLine>();

        public TextOp First { get { return Glyphs[0].Op; } }
        public PdfFont Font { get { return First.State.Font; } }
        public Paint Color { get { return First.State.Tr == 1 || First.State.Tr == 5 ? First.State.Stroke : First.State.Fill; } }

        /// <summary>Degrees, counter-clockwise, in page space.</summary>
        public double Angle { get { return Math.Atan2(U.Y, U.X) * 180 / Math.PI; } }

        public PointD At(double s, double height) { return Origin + U * s + Up * height; }

        public Quad Box { get { return Slice(Start, End); } }

        public Quad Slice(double s0, double s1)
        {
            return new Quad(At(s0, Descent), At(s1, Descent), At(s1, Ascent), At(s0, Ascent));
        }

        /// <summary>Extent without the spaces at the ends. False when there is nothing but spaces.</summary>
        public bool Ink(out double from, out double to)
        {
            from = double.MaxValue;
            to = double.MinValue;
            foreach (Cluster c in Clusters)
            {
                if (c.Text == " ") continue;
                from = Math.Min(from, c.S0);
                to = Math.Max(to, c.S1);
            }
            return to >= from;
        }

        /// <summary>True for a character that the page cannot show because the embedded font lacks its glyph.</summary>
        public bool IsBroken(int cluster)
        {
            Cluster c = Clusters[cluster];
            if (c.Text.Length == 1 && PdfFont.IsPlaceholder(c.Text[0])) return false;
            for (int i = c.First; i < c.First + c.Count; i++)
            {
                GState s = Glyphs[i].Op.State;
                if (s.Tr != 3 && s.Tr != 7 && !s.Font.Shows(Glyphs[i].Char)) return true;
            }
            return false;
        }

        /// <summary>Text of the characters that the page cannot show.</summary>
        public string Broken
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < Clusters.Count; i++)
                    if (IsBroken(i)) sb.Append(Clusters[i].Text);
                return sb.ToString();
            }
        }

        /// <summary>Position along the line of the caret in front of character <paramref name="index"/> of <see cref="Text"/>.</summary>
        public double CaretAt(int index)
        {
            int pos = 0;
            foreach (Cluster c in Clusters)
            {
                if (index < pos + c.Text.Length) return c.S0 + (c.S1 - c.S0) * (index - pos) / c.Text.Length;
                pos += c.Text.Length;
            }
            return End;
        }

        public IEnumerable<TextOp> Ops()
        {
            HashSet<TextOp> seen = new HashSet<TextOp>();
            foreach (LineGlyph g in Glyphs)
                if (seen.Add(g.Op)) yield return g.Op;
        }

        public override string ToString() { return Text; }
    }

    internal static class LineBuilder
    {
        // All in em. A word gap in badly justified text can approach a full em. Where words are set apart by gaps only, the
        // gaps of a tightly set line go down to 0.16; between letters they hardly ever reach 0.14.
        private const double MaxGap = 1.0, MaxOverlap = 0.6, SpaceGap = 0.2, TightGap = 0.155, IdeographGap = 0.45;

        // Two cells of a table are further apart than two words, and the text jumps from one to the other.
        private const double CellGap = 0.36, CellJump = 0.12, CellJumpInside = 0.45;
        private const double MaxBaselineShift = 0.12;

        public static List<TextLine> Build(PageModel m)
        {
            List<TextLine> lines = Collect(m, null), result = new List<TextLine>();
            Dictionary<TextOp, HashSet<int>> cuts = Columns.Find(lines);
            if (cuts != null) lines = Collect(m, cuts);
            foreach (TextLine l in lines)
            {
                Finish(l);
                if (l.Text.Trim().Length > 0) result.Add(l);
            }
            FindTwins(result);
            return result;
        }

        /// <summary>Puts glyphs together that read as one line, except in front of those that are known to begin one.</summary>
        private static List<TextLine> Collect(PageModel m, Dictionary<TextOp, HashSet<int>> cuts)
        {
            List<TextLine> lines = new List<TextLine>();
            TextLine cur = null;
            foreach (TextOp t in m.Texts)
                foreach (TextLine piece in Split(t, m.Rules, cuts))
                {
                    if (cur != null && CanFollow(cur, piece, m.Rules, cuts)) Append(cur, piece);
                    else lines.Add(cur = piece);
                }
            lines = JoinScattered(lines, m.Rules, cuts);
            TakeSpaces(lines);
            return lines;
        }

        /// <summary>
        /// Puts a space that was drawn on its own into the gap it fills. Otherwise it would be lost, and the text would seem to
        /// jump there.
        /// </summary>
        private static void TakeSpaces(List<TextLine> lines)
        {
            HashSet<TextLine> spaces = new HashSet<TextLine>(lines.FindAll(l => !l.Glyphs.Exists(NoSpace))), taken = new HashSet<TextLine>();
            if (spaces.Count == 0 || (long)spaces.Count * lines.Count > 4000000) return;
            foreach (TextLine s in spaces)
                foreach (TextLine l in lines)
                {
                    PointD by = s.Origin - l.Origin;
                    if (Math.Abs(by.Dot(l.N)) > MaxBaselineShift * Math.Min(l.Size, s.Size) || spaces.Contains(l) || !SameDirection(l, s) || IsUnseen(l) != IsUnseen(s)) continue;
                    double shift = by.Dot(l.U), from = shift + s.Glyphs[0].S0, to = shift + s.Glyphs[s.Glyphs.Count - 1].Next, slack = 0.05 * l.Em;
                    int at = l.Glyphs.FindIndex(g => g.S0 > from + slack);
                    if (at <= 0 || l.Glyphs[at].S0 < to - slack || l.Glyphs[at - 1].Next > from + slack) continue;
                    foreach (LineGlyph g in s.Glyphs) l.Glyphs.Insert(at++, new LineGlyph { Op = g.Op, Index = g.Index, S0 = g.S0 + shift, S1 = g.S1 + shift, Next = g.Next + shift });
                    taken.Add(s);
                    break;
                }
            lines.RemoveAll(taken.Contains);
        }

        private static bool IsUnseen(TextLine l) { return l.Glyphs[0].Op.Hidden || l.Glyphs[0].Op.State.Tr == 3; }

        private static bool IsCut(Dictionary<TextOp, HashSet<int>> cuts, TextOp t, int glyph)
        {
            HashSet<int> at;
            return cuts != null && cuts.TryGetValue(t, out at) && at.Contains(glyph);
        }

        /// <summary>Cuts one operator where its own spacing jumps, e.g. a whole table row in a single TJ.</summary>
        private static IEnumerable<TextLine> Split(TextOp t, Rules rules, Dictionary<TextOp, HashSet<int>> cuts)
        {
            if (t.Glyphs.Length == 0) yield break;
            GState s = t.State;
            Matrix m = t.ToPage;
            bool vert = s.Font.Vertical;
            double sign = vert ? Math.Sign(s.FontSize) : Math.Sign(s.FontSize * s.Th);
            PointD along = vert ? m.ApplyVector(0, -sign) : m.ApplyVector(sign, 0);
            PointD up = vert ? m.ApplyVector(1, 0) : m.ApplyVector(0, Math.Sign(s.FontSize) * s.Font.UpSign);
            double k = along.Length;
            if (sign == 0 || k < 1e-9 || up.Length < 1e-9 || double.IsNaN(k) || double.IsInfinity(k)) yield break;

            PointD u = along * (1 / k), n = new PointD(-u.Y, u.X);
            if (up.Dot(n) < 0) n = n * -1;
            double lean = up.Dot(n) / up.Length;
            if (lean < 0.05) yield break;
            double size = Math.Abs(s.FontSize) * s.Font.EmScale * up.Length * lean, em = Math.Abs(s.FontSize * (vert ? 1 : s.Th)) * s.Font.EmScale * k;

            int from = 0, word = 0;
            double ahead = double.MinValue, free = 0;
            PointD first = Start(t, 0, m);
            for (int i = 1; i <= t.Glyphs.Length; i++)
            {
                if (i < t.Glyphs.Length)
                {
                    Glyph p = t.Glyphs[i - 1], w = t.Glyphs[word];
                    double next = (p.X + p.Adv) * sign, x = t.Glyphs[0].X;
                    ahead = IsMark(p.Char.Text) ? Math.Max(ahead, next) : next;
                    double gap = (t.Glyphs[i].X * sign - ahead) * k;
                    free = Math.Max(free, gap);
                    bool space = IsSpace(t.Glyphs[i].Char.Text), cell = !space && word >= from && free > CellJumpInside * em
                        && IsCell(rules, first, u, n, size, em, (w.X - x + w.W) * sign * k, (t.Glyphs[i].X - x) * sign * k);
                    if (!space)
                    {
                        word = i;
                        free = 0;
                    }
                    if (IsCut(cuts, t, i)) cell = true;
                    if ((!cell && IsNext(gap, p.Char.Text, p.Adv * sign * k, em)) || IsMark(t.Glyphs[i].Char.Text)) continue;
                }
                TextLine l = new TextLine
                {
                    Container = t.Container,
                    U = u,
                    N = n,
                    Up = up * (1 / (up.Length * lean)),
                    Size = size,
                    Em = em,
                    Vertical = vert,
                    Origin = Start(t, from, m)
                };
                double x0 = t.Glyphs[from].X;
                for (int g = from; g < i; g++)
                {
                    Glyph gl = t.Glyphs[g];
                    double a = (gl.X - x0) * sign * k, next = a + gl.Adv * sign * k;
                    if (g > from && IsMark(gl.Char.Text)) next = Math.Max(next, l.Glyphs[g - from - 1].Next);
                    l.Glyphs.Add(new LineGlyph { Op = t, Index = g, S0 = a, S1 = a + gl.W * sign * k, Next = next });
                }
                yield return l;
                from = i;
            }
        }

        private static PointD Start(TextOp t, int glyph, Matrix m)
        {
            return (t.Shift(t.Glyphs[glyph].X) * Matrix.Translate(0, t.State.Font.Vertical ? 0 : t.State.Ts) * m).Apply(0, 0);
        }

        /// <summary>
        /// True when a drawn line stands between the end of one word and the start of the next. Only asked where the text jumps:
        /// words joined by a space are one text, even if it runs over the border of its cell.
        /// </summary>
        private static bool IsCell(Rules rules, PointD origin, PointD u, PointD n, double size, double em, double end, double start)
        {
            return start - end > CellGap * em && rules.Between(origin, u, n, size, end - 0.05 * em, start + 0.05 * em);
        }

        /// <summary>
        /// Tells whether a glyph at this distance goes on with the line. Taking back a space is common:
        /// word spacing set wide for one line and corrected afterwards.
        /// </summary>
        private static bool IsNext(double gap, string before, double advance, double em)
        {
            return gap < MaxGap * em && gap > -MaxOverlap * em - (before == " " ? Math.Max(0, advance) : 0);
        }

        private static bool IsMark(string s)
        {
            if (s.Length == 0) return false;
            UnicodeCategory c = CharUnicodeInfo.GetUnicodeCategory(s, 0);
            return c == UnicodeCategory.NonSpacingMark || c == UnicodeCategory.EnclosingMark;
        }

        /// <summary>Any space, also the one that keeps two words together and the wide one between Japanese characters.</summary>
        internal static bool IsSpace(string s) { return s.Length > 0 && char.IsWhiteSpace(s[0]); }

        /// <summary>Chinese and Japanese are written without spaces between words.</summary>
        private static bool IsIdeograph(string s)
        {
            char c = s.Length == 0 ? ' ' : s[0];
            return (c >= 0x3040 && c <= 0x30FF) || (c >= 0x3400 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF);
        }

        private static bool SameDirection(TextLine a, TextLine b)
        {
            return a.Container == b.Container && a.Vertical == b.Vertical && a.U.Dot(b.U) > 0.9998 && a.N.Dot(b.N) > 0.9
                && b.Size < a.Size * 2.5 && a.Size < b.Size * 2.5;
        }

        private static double GapBetween(TextLine a, TextLine b)
        {
            return (b.Origin - a.Origin).Dot(a.U) - a.Glyphs[a.Glyphs.Count - 1].Next;
        }

        private static bool CanFollow(TextLine a, TextLine b, Rules rules, Dictionary<TextOp, HashSet<int>> cuts)
        {
            if (!SameDirection(a, b) || IsCut(cuts, b.Glyphs[0].Op, b.Glyphs[0].Index)) return false;
            if (Math.Abs((b.Origin - a.Origin).Dot(a.N)) > MaxBaselineShift * Math.Min(a.Size, b.Size)) return false;
            double em = Math.Max(a.Em, b.Em), gap = GapBetween(a, b);
            LineGlyph last = a.Glyphs[a.Glyphs.Count - 1];
            if (IsMark(b.Glyphs[0].Char.Text) && gap > -1.2 * em && gap < 0) return true;
            if (!IsNext(gap, last.Char.Text, last.Next - last.S0, em)) return false;
            int end = a.Glyphs.FindLastIndex(NoSpace), start = b.Glyphs.FindIndex(NoSpace);
            if (end < 0 || start < 0) return true;
            double free = gap;
            for (int i = end + 1; i < a.Glyphs.Count; i++) free = Math.Max(free, a.Glyphs[i].S0 - a.Glyphs[i - 1].Next);
            for (int i = 1; i <= start; i++) free = Math.Max(free, b.Glyphs[i].S0 - b.Glyphs[i - 1].Next);
            return free <= CellJump * em || !IsCell(rules, a.Origin, a.U, a.N, Math.Min(a.Size, b.Size), em, a.Glyphs[end].S1, (b.Origin - a.Origin).Dot(a.U) + b.Glyphs[start].S0);
        }

        private static bool NoSpace(LineGlyph g) { return !IsSpace(g.Char.Text); }

        private static void Append(TextLine a, TextLine b)
        {
            double shift = (b.Origin - a.Origin).Dot(a.U), ahead = a.Glyphs[a.Glyphs.Count - 1].Next;
            bool marks = true;
            foreach (LineGlyph g in b.Glyphs)
            {
                LineGlyph c = g;
                c.S0 += shift;
                c.S1 += shift;
                c.Next += shift;
                if (marks &= IsMark(c.Char.Text)) c.Next = ahead = Math.Max(ahead, c.Next);
                a.Glyphs.Add(c);
            }
        }

        /// <summary>Second pass for files that do not write a line from left to right in one go.</summary>
        private static List<TextLine> JoinScattered(List<TextLine> lines, Rules rules, Dictionary<TextOp, HashSet<int>> cuts)
        {
            int n = lines.Count;
            if (n < 2 || n > 6000) return lines;
            int[] next = new int[n], prev = new int[n];
            double[] gapTo = new double[n];
            for (int i = 0; i < n; i++)
            {
                next[i] = prev[i] = -1;
                gapTo[i] = double.MaxValue;
            }
            for (int i = 0; i < n; i++)
            {
                int best = -1;
                double bestGap = double.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    TextLine a = lines[i], b = lines[j];
                    double dy = (b.Origin - a.Origin).Dot(a.N);
                    if (dy > a.Size || dy < -a.Size || !CanFollow(a, b, rules, cuts)) continue;
                    double gap = Math.Abs(GapBetween(a, b));
                    if (gap >= bestGap) continue;
                    best = j;
                    bestGap = gap;
                }
                if (best < 0 || bestGap >= gapTo[best]) continue;
                if (prev[best] >= 0) next[prev[best]] = -1;
                next[i] = best;
                prev[best] = i;
                gapTo[best] = bestGap;
            }
            bool[] used = new bool[n];
            List<TextLine> r = new List<TextLine>();
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < n; i++)
                {
                    // The second pass picks up members of a cycle, which have no head.
                    if (used[i] || (pass == 0 && prev[i] >= 0)) continue;
                    TextLine head = lines[i];
                    used[i] = true;
                    r.Add(head);
                    for (int j = next[i]; j >= 0 && !used[j]; j = next[j])
                    {
                        used[j] = true;
                        Append(head, lines[j]);
                    }
                }
            return r;
        }

        private static void Finish(TextLine l)
        {
            double asc = double.MinValue, desc = double.MaxValue;
            l.Start = double.MaxValue;
            l.End = double.MinValue;
            l.Invisible = l.Hidden = true;
            int visible = 0;
            foreach (LineGlyph g in l.Glyphs)
            {
                TextOp t = g.Op;
                l.Start = Math.Min(l.Start, g.S0);
                l.End = Math.Max(l.End, g.S1);
                l.Z = Math.Max(l.Z, t.Z);
                if (!t.Hidden) l.Hidden = false;
                bool shown = t.State.Tr != 3 && t.State.Tr != 7 && t.State.FillAlpha * t.State.GroupAlpha > 0.02 && t.Bounds.Overlaps(t.State.Clip);
                if (shown) l.Invisible = false;
                if (l.Vertical)
                {
                    RectD b = t.GlyphBox(g.Index).Bounds;
                    foreach (PointD p in new[] { new PointD(b.X0, b.Y0), new PointD(b.X1, b.Y1) })
                    {
                        double h = (p - l.Origin).Dot(l.N);
                        asc = Math.Max(asc, h);
                        desc = Math.Min(desc, h);
                    }
                }
                else
                {
                    double size = Math.Abs(t.State.FontSize) * Math.Abs(t.ToPage.Det) / Math.Max(1e-9, t.ToPage.ApplyVector(1, 0).Length);
                    asc = Math.Max(asc, t.State.Font.Ascent * size);
                    desc = Math.Min(desc, t.State.Font.Descent * size);
                }
                if (g.Char.Text == " ") continue;
                visible++;
                if (t.Glyphs[g.Index].Covered) l.CoveredGlyphs++;
            }
            l.Ascent = asc;
            l.Descent = desc;
            l.Covered = l.CoveredGlyphs * 2 > visible;
            BuildClusters(l);
        }

        private static void BuildClusters(TextLine l)
        {
            // Letter-spaced text has a constant extra gap that must not be read as spaces.
            List<double> gaps = new List<double>();
            for (int i = 1; i < l.Glyphs.Count; i++) gaps.Add(l.Glyphs[i].S0 - l.Glyphs[i - 1].Next);
            gaps.Sort();
            double usual = gaps.Count >= 4 ? Math.Max(0, gaps[gaps.Count / 2]) : 0;
            if (usual > 0.6 * l.Em) usual = 0;
            bool tight = IsSpaceless(l, usual);

            StringBuilder text = new StringBuilder();
            for (int i = 0; i < l.Glyphs.Count; i++)
            {
                LineGlyph g = l.Glyphs[i];
                string t = g.Char.Text;
                if (i > 0)
                {
                    Cluster p = l.Clusters[l.Clusters.Count - 1];
                    if (IsMark(t) && !p.IsGap)
                    {
                        text.Length -= p.Text.Length;
                        p.Text = Unicode.Compose(p.Text + t);
                        p.Count++;
                        p.S1 = Math.Max(p.S1, g.S1);
                        l.Clusters[l.Clusters.Count - 1] = p;
                        text.Append(p.Text);
                        continue;
                    }
                    double end = l.Glyphs[i - 1].Next, gap = g.S0 - end;
                    double space = IsIdeograph(t) && IsIdeograph(p.Text) ? IdeographGap : tight && !(t == "." && p.Text == ".") ? TightGap : SpaceGap;
                    if (gap - usual > space * Math.Max(l.Em, 1e-9) && !IsSpace(t) && !IsSpace(p.Text))
                    {
                        l.Clusters.Add(new Cluster { Text = " ", First = i, Count = 0, S0 = end, S1 = g.S0 });
                        text.Append(' ');
                    }
                }
                l.Clusters.Add(new Cluster { Text = t, First = i, Count = 1, S0 = g.S0, S1 = g.S1 });
                text.Append(t);
            }
            l.Text = text.ToString();
        }

        /// <summary>Whether the words are mostly just set apart. A few real spaces may have been typed in later.</summary>
        private static bool IsSpaceless(TextLine l, double usual)
        {
            int spaces = 0, gaps = 0, ink = -1;
            for (int i = 0; i < l.Glyphs.Count; i++)
            {
                if (!NoSpace(l.Glyphs[i])) continue;
                if (ink >= 0 && ink < i - 1) spaces++;
                else if (ink >= 0 && l.Glyphs[i].S0 - l.Glyphs[ink].Next - usual > TightGap * l.Em) gaps++;
                ink = i;
            }
            return spaces == 0 || gaps >= spaces;
        }

        private static void FindTwins(List<TextLine> lines)
        {
            Dictionary<string, List<TextLine>> byText = new Dictionary<string, List<TextLine>>(StringComparer.Ordinal);
            foreach (TextLine l in lines)
            {
                List<TextLine> same;
                if (!byText.TryGetValue(l.Text, out same)) byText[l.Text] = same = new List<TextLine>();
                foreach (TextLine o in same)
                {
                    if (!SameDirection(l, o) || (l.Origin - o.Origin).Length > 0.12 * Math.Min(l.Size, o.Size) || l.Covered != o.Covered) continue;
                    l.Twins.Add(o);
                    o.Twins.Add(l);
                }
                same.Add(l);
            }
        }
    }
}
