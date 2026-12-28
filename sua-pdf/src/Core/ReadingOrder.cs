using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>The order in which someone reads the lines of a page.</summary>
    public static class ReadingOrder
    {
        private sealed class Spot
        {
            public TextLine Line;
            public PointD At;
            public double Size;
            public int Row, Number;
        }

        /// <summary>The lines from the top down, and those side by side from left to right, the way the page is shown.</summary>
        /// <param name="gone">Where a line began that is not on the page any more; a null takes its place in the order.</param>
        public static List<TextLine> Of(PageModel m, PointD? gone = null, double size = 0)
        {
            Matrix d = m.Page.ToDisplay;
            List<Spot> all = new List<Spot>();
            HashSet<TextLine> twins = new HashSet<TextLine>();
            foreach (TextLine l in m.Lines)
            {
                if (l.Hidden || twins.Contains(l) || l.Text.Trim().Length == 0) continue;
                foreach (TextLine t in l.Twins) twins.Add(t);
                all.Add(new Spot { Line = l, At = d.Apply(l.Origin), Size = l.Size, Number = all.Count });
            }
            if (gone != null) all.Add(new Spot { At = d.Apply(gone.Value), Size = size, Number = all.Count });

            // First the rows, then the order inside of them. Comparing two lines with a tolerance would not give an
            // order: the first could be level with the second, and the second with the third, but not the first with the third.
            all.Sort(delegate(Spot a, Spot b) { return a.At.Y != b.At.Y ? a.At.Y.CompareTo(b.At.Y) : Across(a, b); });
            int row = 0;
            double top = 0, last = 0, smallest = double.MaxValue;
            foreach (Spot s in all)
            {
                if (s.At.Y - top > 0.4 * Math.Min(s.Size, smallest) && s.At.Y - last > 0.01 || row == 0)
                {
                    row++;
                    top = s.At.Y;
                    smallest = double.MaxValue;
                }
                s.Row = row;
                smallest = Math.Min(smallest, s.Size);
                last = s.At.Y;
            }
            all.Sort(delegate(Spot a, Spot b) { return a.Row != b.Row ? a.Row.CompareTo(b.Row) : Across(a, b); });
            return all.ConvertAll(s => s.Line);
        }

        /// <summary>From left to right; the rest only makes sure that the order is always the same.</summary>
        private static int Across(Spot a, Spot b)
        {
            return a.At.X != b.At.X ? a.At.X.CompareTo(b.At.X) : a.At.Y != b.At.Y ? a.At.Y.CompareTo(b.At.Y) : a.Number.CompareTo(b.Number);
        }
    }
}
