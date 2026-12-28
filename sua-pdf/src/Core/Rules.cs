using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>
    /// The drawn lines of a page. One that stands between two words means that they are in different cells of a table,
    /// however close to each other they are.
    /// </summary>
    internal sealed class Rules
    {
        private struct Rule
        {
            public PointD A, B;
        }

        // In points. Something shorter is not the side of a cell, something thicker is an area.
        private const double Shortest = 4, Thickest = 3;
        private const double Tile = 48;
        private const int Most = 40000;
        private readonly Dictionary<long, List<Rule>> tiles = new Dictionary<long, List<Rule>>();
        private int count;

        /// <summary>Takes the lines out of a path that is painted: what is stroked, and boxes as thin as a line.</summary>
        public void AddPath(List<PointD> points, List<int> parts, bool stroke, RectD clip)
        {
            for (int i = 0; i < parts.Count && count < Most; i++)
            {
                int from = parts[i], to = i + 1 < parts.Count ? parts[i + 1] : points.Count;
                if (stroke)
                    for (int k = from + 1; k < to; k++) Add(points[k - 1], points[k], clip);
                else if (to - from == 4 || to - from == 5)
                {
                    PointD a = points[from], b = points[from + 1], c = points[from + 2], d = points[from + 3];
                    if ((a + c - b - d).Length > 0.1) continue;
                    double w = (b - a).Length, h = (c - b).Length;
                    if (Math.Min(w, h) > Thickest || Math.Max(w, h) < 3 * Math.Min(w, h)) continue;
                    if (w < h) Add((a + b) * 0.5, (c + d) * 0.5, clip);
                    else Add((a + d) * 0.5, (b + c) * 0.5, clip);
                }
            }
        }

        private void Add(PointD a, PointD b, RectD clip)
        {
            double length = (b - a).Length;
            if (count >= Most || !(length >= Shortest) || length > 1e5) return;
            RectD box = RectD.Empty;
            box.Add(a);
            box.Add(b);
            if (!box.Inflate(0.5).Overlaps(clip)) return;
            count++;
            // Marks every tile near it; Between looks a quarter of a tile further than it has to.
            int steps = (int)Math.Ceiling(length / (Tile / 2));
            long last = long.MinValue;
            for (int i = 0; i <= steps; i++)
            {
                PointD p = a + (b - a) * (i / (double)steps);
                long key = Key((int)Math.Floor(p.X / Tile), (int)Math.Floor(p.Y / Tile));
                if (key == last) continue;
                last = key;
                List<Rule> l;
                if (!tiles.TryGetValue(key, out l)) tiles[key] = l = new List<Rule>();
                l.Add(new Rule { A = a, B = b });
            }
        }

        private static long Key(int x, int y) { return ((long)x << 32) ^ (uint)y; }

        /// <summary>
        /// True when a line crosses the lower half of the letters between two places on a baseline. It has to stand upright to
        /// the text: slanted text that runs over a table is not in its cells.
        /// </summary>
        public bool Between(PointD origin, PointD u, PointD n, double size, double from, double to)
        {
            if (count == 0 || !(to > from)) return false;
            double low = 0.1 * size, high = 0.5 * size;
            RectD box = RectD.Empty;
            box.Add(origin + u * from + n * low);
            box.Add(origin + u * from + n * high);
            box.Add(origin + u * to + n * low);
            box.Add(origin + u * to + n * high);
            box = box.Inflate(Tile / 4);
            int x1 = (int)Math.Floor(box.X1 / Tile), y1 = (int)Math.Floor(box.Y1 / Tile);
            for (int x = (int)Math.Floor(box.X0 / Tile); x <= x1; x++)
                for (int y = (int)Math.Floor(box.Y0 / Tile); y <= y1; y++)
                {
                    List<Rule> l;
                    if (!tiles.TryGetValue(Key(x, y), out l)) continue;
                    foreach (Rule r in l)
                    {
                        PointD a = r.A - origin, b = r.B - origin;
                        double ha = a.Dot(n), hb = b.Dot(n);
                        if (Math.Min(ha, hb) > low || Math.Max(ha, hb) < high) continue;
                        double sa = a.Dot(u), k = (b.Dot(u) - sa) / (hb - ha);
                        if (Math.Abs(k) > 0.2) continue;
                        double at = sa + (low - ha) * k, end = sa + (high - ha) * k;
                        if (at > from && at < to && end > from && end < to) return true;
                    }
                }
            return false;
        }
    }
}
