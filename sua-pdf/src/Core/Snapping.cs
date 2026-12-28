using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>
    /// Finds positions that bring a line in line with the text around it: while the user drags it, and
    /// when a line that another program has pushed aside gets its old look back.
    /// </summary>
    public static class Snapping
    {
        private struct Option
        {
            public Edge Edge;

            /// <summary>How far the line has to go, and the point of the other line it then lines up with.</summary>
            public double By;
            public PointD With;

            /// <summary>Near lines count more than distant ones.</summary>
            public double Weight;
        }

        /// <summary>
        /// Corrects a move so that an edge or the baseline meets that of other lines, when one is within reach.
        /// </summary>
        /// <param name="only">The edge to look at, or Auto for all.</param>
        /// <param name="guides">Receives the ends of the guide lines to show; may be null.</param>
        public static PointD Adjust(PageModel m, TextLine l, PointD move, double reachAlong, double reachAcross, Edge only, List<PointD[]> guides)
        {
            double a, b;
            if (!l.Ink(out a, out b)) return move;
            double ds = move.Dot(l.U), dn = move.Dot(l.N), oa, ob;
            List<TextLine> others = new List<TextLine>();
            foreach (TextLine o in m.Lines)
                if (o != l && !o.Hidden && !l.Twins.Contains(o) && o.Vertical == l.Vertical && o.U.Dot(l.U) > 0.9998 && o.Ink(out oa, out ob)) others.Add(o);

            List<Option> along = new List<Option>(), across = new List<Option>();
            foreach (TextLine o in others)
            {
                double s = Shift(o, l, dn, ds, out oa, out ob);
                if (Math.Abs(s) < 0.5 * l.Size) continue;
                double w = Math.Exp(-Math.Abs(s) / (4 * l.Size));
                if (only == Edge.Auto || only == Edge.Start || only == Edge.Both) along.Add(new Option { Edge = Edge.Start, Weight = w, By = oa - a, With = o.At(o.Start, 0) });
                if (only == Edge.Auto || only == Edge.End) along.Add(new Option { Edge = Edge.End, Weight = w, By = ob - b, With = o.At(o.End, 0) });
                if (only == Edge.Auto || only == Edge.Center) along.Add(new Option { Edge = Edge.Center, Weight = w, By = (oa + ob - a - b) / 2, With = o.At((o.Start + o.End) / 2, 0) });
            }
            Option side, row;
            bool sideFound = Choose(along, reachAlong, out side);
            if (sideFound) ds += side.By;

            // Text on the same row, and the regular distance between the lines of a list.
            List<double> above = new List<double>(), below = new List<double>();
            foreach (TextLine o in others)
            {
                double n = Shift(o, l, dn, ds, out oa, out ob);
                if (Math.Abs(n) < 0.5 * l.Size) across.Add(new Option { Weight = 1, By = n, With = o.At(oa > b ? o.Start : o.End, 0) });
                else if (Math.Abs(oa - a) < 0.1 * l.Size) (n > 0 ? above : below).Add(n);
            }
            above.Sort();
            below.Sort(delegate(double x, double y) { return y.CompareTo(x); });
            foreach (List<double> v in new[] { above, below })
                if (v.Count > 1 && Math.Abs(v[1] - v[0]) < 3 * l.Size) across.Add(new Option { Weight = 0.5, By = 2 * v[0] - v[1], With = new PointD(double.NaN, 0) });
            bool rowFound = Choose(across, reachAcross, out row);
            if (rowFound) dn += row.By;

            if (guides != null)
            {
                PointD to = l.U * ds + l.N * dn;
                if (sideFound) guides.Add(new[] { side.With, l.At(side.Edge == Edge.Start ? a : side.Edge == Edge.End ? b : (a + b) / 2, 0) + to });
                if (rowFound && !double.IsNaN(row.With.X)) guides.Add(new[] { row.With, l.At(a, 0) + to });
            }
            return l.U * ds + l.N * dn;
        }

        /// <summary>Extents of another line and its distance across, seen from the moved line.</summary>
        private static double Shift(TextLine o, TextLine l, double dn, double ds, out double from, out double to)
        {
            PointD d = o.Origin - l.Origin;
            o.Ink(out from, out to);
            from += d.Dot(l.U) - ds;
            to += d.Dot(l.U) - ds;
            return d.Dot(l.N) - dn;
        }

        /// <summary>The nearest option; one that several lines agree on may be a little further away.</summary>
        private static bool Choose(List<Option> all, double reach, out Option best)
        {
            best = new Option();
            double least = double.MaxValue;
            foreach (Option o in all)
            {
                if (Math.Abs(o.By) > reach) continue;
                double weight = 0;
                foreach (Option p in all)
                    if (p.Edge == o.Edge && Math.Abs(p.By - o.By) < 0.3) weight += p.Weight;
                double cost = Math.Abs(o.By) / reach - 0.4 * Math.Min(weight, 2);
                if (cost >= least) continue;
                least = cost;
                best = o;
            }
            return least < double.MaxValue;
        }
    }
}
