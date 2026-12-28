using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>What stays put when the length of a line changes.</summary>
    public enum Edge
    {
        /// <summary>Find out from the surrounding text.</summary>
        Auto,
        Start,
        Center,
        End,

        /// <summary>Both ends: the spaces between words take up the difference.</summary>
        Both
    }

    /// <summary>
    /// Works out how a line was aligned. PDF does not record it, yet an amount in a right-aligned
    /// column or a centred heading has to stay aligned after an edit instead of jumping aside.
    /// </summary>
    public static class Alignment
    {
        private struct Near
        {
            public TextLine Line;
            public double Away, A, B, Space;
            public bool Stretched;
        }

        public static Edge Guess(PageModel m, TextLine l)
        {
            double a, b;
            if (!l.Ink(out a, out b)) return Edge.Start;
            // Rounded letter widths add up, but a lone neighbour that is merely close may be so by chance.
            double tol = Math.Max(0.35, 0.05 * l.Size), exact = 0.1 + 0.0002 * l.Size * l.Clusters.Count;
            double space = WordSpace(l);
            bool stretched = IsStretched(l), anyStretched = stretched;
            int words = l.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length;

            List<Near> all = new List<Near>(), near = new List<Near>();
            foreach (TextLine o in m.Lines)
            {
                double oa, ob;
                if (o == l || o.Hidden || l.Twins.Contains(o) || o.Vertical != l.Vertical || o.U.Dot(l.U) < 0.9998 || !o.Ink(out oa, out ob)) continue;
                PointD d = o.Origin - l.Origin;
                double s = d.Dot(l.U);
                Near n = new Near { Line = o, Away = Math.Abs(d.Dot(l.N)), A = oa + s, B = ob + s };
                if (n.Away < 0.5 * l.Size) continue;
                n.Space = WordSpace(o);
                n.Stretched = IsStretched(o);
                all.Add(n);
                if (n.Away < 14 * l.Size && o.Size < l.Size * 1.6 && l.Size < o.Size * 1.6 && n.B > a && n.A < b) near.Add(n);
            }
            near.Sort(delegate(Near x, Near y) { return x.Away.CompareTo(y.Away); });
            if (near.Count > 8) near.RemoveRange(8, near.Count - 8);

            int left = 0, right = 0, center = 0, both = 0, closest = int.MaxValue;
            double width = 0, rightOff = double.MaxValue, centerOff = double.MaxValue;
            List<double> starts = new List<double>();
            for (int i = 0; i < near.Count; i++)
            {
                Near n = near[i];
                bool la = Math.Abs(n.A - a) < tol, rb = Math.Abs(n.B - b) < tol;
                if (la) left++;
                if (rb)
                {
                    right++;
                    anyStretched |= n.Stretched;
                    rightOff = Math.Min(rightOff, Math.Abs(n.B - b));
                    starts.Add(n.A);
                    width = Math.Max(width, n.B - n.A);
                }
                if (la && Math.Abs(n.B - b) < 0.2 * l.Em && ShareFont(l, n.Line))
                {
                    // Good typesetting lets a hyphen or a comma at the end of a line stick out a little.
                    closest = Math.Min(closest, i);
                    // Lines of the same length by chance have word spaces as their fonts have them; justified ones have not.
                    if (rb && (stretched || n.Stretched) && !(Math.Abs(n.Space - space) < 0.01 * l.Em)) both++;
                }
                if (la || rb || Math.Abs(n.A + n.B - a - b) >= 2 * tol) continue;
                center++;
                centerOff = Math.Min(centerOff, Math.Abs(n.A + n.B - a - b) / 2);
            }
            if (right == 1 && rightOff > exact && !IsNumber(l.Text)) right = 0;
            if (center == 1 && centerOff > exact) center = 0;

            if (words >= 3 && !IsNumber(l.Text))
            {
                // A single one says little, unless the line right above or below is as long.
                if (both > 1 || (both == 1 && closest < 2)) return Edge.Both;
                // The indented first line of a justified paragraph is nearly as long as the lines that end where it ends.
                if (right >= 2 && anyStretched && b - a > 0.75 * width && Densest(starts, tol) >= 2) return Edge.Both;
            }
            if (right > left) return Edge.End;
            if (left > right) return Edge.Start;
            // Lines of the very same length say nothing; one of another length with the same middle does.
            if ((center > 0 && left == right) || InCell(m, l, a, b, tol)) return Edge.Center;
            // Amounts with the same number of digits line up on both sides.
            if (left > 0) return IsNumber(l.Text) ? Edge.End : Edge.Start;

            // Alone on the page: compare with the margins that most other lines keep to.
            List<double> lefts = new List<double>(), rights = new List<double>();
            foreach (Near n in all)
            {
                lefts.Add(n.A);
                rights.Add(n.B);
            }
            double leftMargin, rightMargin;
            int atLeft = Densest(lefts, tol, out leftMargin), atRight = Densest(rights, tol, out rightMargin);
            if (atRight >= 3 && Math.Abs(b - rightMargin) < tol && Math.Abs(a - leftMargin) > tol) return Edge.End;
            if (atLeft < 3 || b - a > 0.85 * (rightMargin - leftMargin)) return Edge.Start;
            if (atRight >= 3 && Math.Abs(a + b - leftMargin - rightMargin) < 3 * tol) return Edge.Center;
            return Edge.Start;
        }

        /// <summary>Average distance between words; NaN for a single word.</summary>
        private static double WordSpace(TextLine l)
        {
            double sum = 0, end = double.NaN;
            int n = 0;
            bool blank = false;
            foreach (Cluster c in l.Clusters)
            {
                if (c.Text == " ")
                {
                    blank = true;
                    continue;
                }
                if (blank && !double.IsNaN(end))
                {
                    sum += c.S0 - end;
                    n++;
                }
                blank = false;
                end = c.S1;
            }
            return n == 0 ? double.NaN : sum / n;
        }

        private static bool ShareFont(TextLine a, TextLine b)
        {
            HashSet<string> names = new HashSet<string>();
            foreach (TextOp t in a.Ops()) names.Add(FontLibrary.BaseKey(t.State.Font.Name));
            foreach (TextOp t in b.Ops())
                if (names.Contains(FontLibrary.BaseKey(t.State.Font.Name))) return true;
            return false;
        }

        /// <summary>False when the words are just one ordinary space of their font apart. Text recognition fits whole lines by their width.</summary>
        private static bool IsStretched(TextLine l)
        {
            double sum = 0, spaces = 0;
            int n = 0, last = -1;
            if (Math.Abs(l.First.State.Th - 1) > 0.001) return true;
            for (int i = 0; i < l.Glyphs.Count; i++)
            {
                LineGlyph g = l.Glyphs[i];
                if (g.Char.Text == " ")
                {
                    spaces += g.S1 - g.S0;
                    continue;
                }
                if (last >= 0 && last < i - 1)
                {
                    LineGlyph p = l.Glyphs[last];
                    sum += g.S0 - p.S1 - spaces - (p.Next - p.S1) * (i - last);
                    n++;
                }
                last = i;
                spaces = 0;
            }
            return n == 0 || Math.Abs(sum / n) > 0.02 * l.Em;
        }

        private static int Densest(List<double> v, double tol)
        {
            double at;
            return Densest(v, tol, out at);
        }

        /// <summary>Size and position of the largest group of values that lie within the tolerance.</summary>
        private static int Densest(List<double> v, double tol, out double at)
        {
            v.Sort();
            int best = 0;
            at = 0;
            for (int i = 0, j = 0; j < v.Count; j++)
            {
                while (v[j] - v[i] > 2 * tol) i++;
                if (j - i + 1 <= best) continue;
                best = j - i + 1;
                at = (v[i] + v[j]) / 2;
            }
            return best;
        }

        private static bool IsNumber(string s)
        {
            int digits = 0, other = 0;
            foreach (char c in s)
                if (char.IsDigit(c)) digits++;
                else if (char.IsLetter(c)) other++;
            // An amount may carry a unit, but a phone number behind a label is ordinary text.
            return digits > 0 && other <= 3;
        }

        /// <summary>True when the line sits in the middle between two upright edges, as in a table cell or a button.</summary>
        private static bool InCell(PageModel m, TextLine l, double a, double b, double tol)
        {
            double before = double.MinValue, after = double.MaxValue, height = 0.5 * l.Ascent;
            foreach (ShapeItem s in m.Shapes)
            {
                if (s.Kind != ShapeKind.Path || s.Hidden || s.Outline != null) continue;
                double s0 = double.MaxValue, s1 = double.MinValue, n0 = double.MaxValue, n1 = double.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    PointD d = s.Quad[i] - l.Origin;
                    s0 = Math.Min(s0, d.Dot(l.U));
                    s1 = Math.Max(s1, d.Dot(l.U));
                    n0 = Math.Min(n0, d.Dot(l.N));
                    n1 = Math.Max(n1, d.Dot(l.N));
                }
                if (n0 > 0 || n1 < height) continue;
                foreach (double e in new[] { s0, s1 })
                    if (e <= a + tol) before = Math.Max(before, e);
                    else if (e >= b - tol) after = Math.Min(after, e);
            }
            if (before == double.MinValue || after == double.MaxValue) return false;
            double left = a - before, right = after - b;
            return Math.Abs(left - right) < 3 * tol && left + right > 0.6 * l.Size;
        }
    }
}
