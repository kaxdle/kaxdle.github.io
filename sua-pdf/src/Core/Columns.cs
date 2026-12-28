using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>
    /// Finds columns that are too close to be told apart by the gap alone, such as two columns of text or a table without
    /// lines: the same strip of the page stays empty in several rows, one below the other.
    /// </summary>
    internal static class Columns
    {
        // In em. A strip has to be wider than the usual space between two words.
        private const double Narrowest = 0.5, Suspicious = 0.55;

        /// <summary>
        /// Rows that share the strip. A few are enough when the gap is wider than all others in its line, some more when it
        /// is wider than most, and nobody sets that many in a row with a hole at the same place by chance.
        /// </summary>
        private const int Few = 3, Some = 5, Many = 8;

        private sealed class Row
        {
            public TextLine Line;

            /// <summary>Height of the baseline on the page, across the text, and where the line begins, along it.</summary>
            public double H, Base;

            /// <summary>Start and end of every word, along the text.</summary>
            public readonly List<double> From = new List<double>(), To = new List<double>();

            /// <summary>For the gap before each word: the glyph to cut in front of, and the widest part without any glyph.</summary>
            public readonly List<int> Cut = new List<int>();
            public readonly List<double> Free = new List<double>();
        }

        /// <summary>The glyphs that have to begin a line of their own; null when there are none.</summary>
        public static Dictionary<TextOp, HashSet<int>> Find(List<TextLine> lines)
        {
            Dictionary<TextOp, HashSet<int>> cuts = null;
            List<List<Row>> groups = new List<List<Row>>();
            foreach (TextLine l in lines)
            {
                if (l.Vertical || l.Glyphs[0].Op.Hidden) continue;
                List<Row> group = groups.Find(delegate(List<Row> g) { return g[0].Line.U.Dot(l.U) > 0.9998 && g[0].Line.N.Dot(l.N) > 0.9; });
                if (group == null)
                {
                    if (groups.Count > 40) continue;
                    groups.Add(group = new List<Row>());
                }
                PointD u = group.Count == 0 ? l.U : group[0].Line.U, n = group.Count == 0 ? l.N : group[0].Line.N;
                group.Add(Words(l, u, n));
            }
            foreach (List<Row> g in groups)
            {
                if (g.Count < Few) continue;
                g.Sort(delegate(Row a, Row b) { return a.H.CompareTo(b.H); });
                for (int i = 0; i < g.Count; i++)
                    foreach (int k in Cuts(g, i))
                    {
                        LineGlyph c = g[i].Line.Glyphs[g[i].Cut[k]];
                        HashSet<int> at;
                        if (cuts == null) cuts = new Dictionary<TextOp, HashSet<int>>();
                        if (!cuts.TryGetValue(c.Op, out at)) cuts[c.Op] = at = new HashSet<int>();
                        at.Add(c.Index);
                    }
            }
            return cuts;
        }

        private static Row Words(TextLine l, PointD u, PointD n)
        {
            PointD zero = new PointD(0, 0);
            Row r = new Row { Line = l, H = (l.Origin - zero).Dot(n), Base = (l.Origin - zero).Dot(u) };
            double free = 0;
            int cut = 0;
            for (int i = 0; i < l.Glyphs.Count; i++)
            {
                LineGlyph g = l.Glyphs[i];
                double gap = i == 0 ? 0 : g.S0 - l.Glyphs[i - 1].Next;
                if (gap > free)
                {
                    free = gap;
                    cut = i;
                }
                if (LineBuilder.IsSpace(g.Char.Text)) continue;
                int last = r.To.Count - 1;
                if (last >= 0 && r.Base + g.S0 - r.To[last] < 0.15 * l.Em) r.To[last] = Math.Max(r.To[last], r.Base + g.S1);
                else
                {
                    r.From.Add(r.Base + g.S0);
                    r.To.Add(r.Base + g.S1);
                    r.Cut.Add(cut);
                    r.Free.Add(free);
                }
                free = 0;
            }
            return r;
        }

        /// <summary>The words of a row that begin a new column.</summary>
        private static List<int> Cuts(List<Row> g, int i)
        {
            Row r = g[i];
            double em = r.Line.Em;
            List<int> found = new List<int>();
            List<double> others = new List<double>();
            int[] rows = new int[r.From.Count];
            for (int k = 1; k < rows.Length; k++)
            {
                double gap = r.From[k] - r.To[k - 1];
                if (gap >= Suspicious * em && r.Free[k] >= Narrowest * em && !IsLabel(r, k) && !IsLeader(r.Line, r.Cut[k])) rows[k] = Math.Max(Count(g, i, k, 1), Count(g, i, k, -1));
                if (rows[k] < Few) others.Add(gap);
            }
            others.Sort();
            double widest = others.Count == 0 ? 0 : others[others.Count - 1], most = others.Count == 0 ? 0 : others[others.Count * 3 / 4];
            for (int k = 1; k < rows.Length; k++)
                if (rows[k] >= Many || (rows[k] >= Few && r.From[k] - r.To[k - 1] > 1.3 * (rows[k] >= Some ? most : widest))) found.Add(k);
            return found;
        }

        /// <summary>A bullet or a number stays with the text behind it, although every item of a list has the same gap.</summary>
        private static bool IsLabel(Row r, int k)
        {
            if (k != 1) return false;
            string label = "";
            for (int i = 0; i < r.Cut[1]; i++) label += r.Line.Glyphs[i].Char.Text;
            label = label.Trim();
            if (label.Length == 0 || label.Length > 6) return false;
            char last = label[label.Length - 1], next = ' ';
            for (int i = r.Cut[1]; i < r.Line.Glyphs.Count && next == ' '; i++)
                if (r.Line.Glyphs[i].Char.Text.Length > 0) next = r.Line.Glyphs[i].Char.Text[0];
            if (".):]".IndexOf(last) >= 0) return !char.IsDigit(next);
            bool number = true;
            foreach (char c in label) number &= char.IsDigit(c) || c == '.';
            return number || label.Length < 3 ? char.IsLetter(next) || !char.IsLetterOrDigit(last) : false;
        }

        /// <summary>Dots that lead to a page number belong to the line, wherever they begin.</summary>
        private static bool IsLeader(TextLine l, int cut)
        {
            string before = "", behind = "";
            for (int i = cut - 1; i >= 0 && before.Length < 2; i--) before += l.Glyphs[i].Char.Text.Trim();
            for (int i = cut; i < l.Glyphs.Count && behind.Length < 2; i++) behind += l.Glyphs[i].Char.Text.Trim();
            foreach (string s in new[] { before, behind })
                if (s.Length > 1 && s[0] == s[1] && ".·…_-~".IndexOf(s[0]) >= 0) return true;
            return false;
        }

        /// <summary>Rows with words on both sides of the strip, going one way first and then the other.</summary>
        private static int Count(List<Row> g, int i, int k, int way)
        {
            double x0 = g[i].To[k - 1], x1 = g[i].From[k];
            int rows = 1;
            if (Walk(g, i, way, ref x0, ref x1, ref rows)) Walk(g, i, -way, ref x0, ref x1, ref rows);
            return rows;
        }

        /// <summary>False when something else stands in the gap itself, such as an index a little lower.</summary>
        private static bool Walk(List<Row> g, int i, int way, ref double x0, ref double x1, ref int rows)
        {
            double size = g[i].Line.Size, em = g[i].Line.Em, h = g[i].H;
            int j = i + way;
            for (; j >= 0 && j < g.Count && Math.Abs(g[j].H - h) <= 0.45 * size; j += way)
                for (int w = 0; w < g[j].From.Count; w++)
                    if (g[j].From[w] < x1 && g[j].To[w] > x0)
                    {
                        rows = 0;
                        return false;
                    }
            while (rows < Many && j >= 0 && j < g.Count && Math.Abs(g[j].H - h) < 2.6 * size)
            {
                h = g[j].H;
                double a = x0, b = x1;
                bool left = false, right = false;
                for (; j >= 0 && j < g.Count && Math.Abs(g[j].H - h) <= 0.45 * size; j += way)
                {
                    Row r = g[j];
                    for (int w = 0; w < r.From.Count; w++)
                    {
                        double from = r.From[w], to = r.To[w];
                        if (to <= a) left = true;
                        else if (from >= b) right = true;
                        else if (from < a && to < b)
                        {
                            a = to;
                            left = true;
                        }
                        else if (from > a && to > b)
                        {
                            b = from;
                            right = true;
                        }
                        else return true;
                    }
                }
                if (b - a < Narrowest * em) return true;
                x0 = a;
                x1 = b;
                if (left && right) rows++;
            }
            return true;
        }
    }
}
