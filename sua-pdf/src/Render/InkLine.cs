using System;
using System.Collections.Generic;

namespace SuaPdf.Render
{
    /// <summary>Tells from a picture how large a line of writing is and where it stands.</summary>
    public static class InkLine
    {
        /// <summary>Usual height of small letters, and of capitals and digits, as parts of the size of the font.</summary>
        private const double Small = 0.51, Tall = 0.71;

        /// <summary>The least darkness that counts as part of a ruled line.</summary>
        private const double Faint = 0.12;

        /// <param name="ink">How dark each pixel is compared to the paper, from 0 to 1; rows from the top down.</param>
        /// <param name="left">The first column with writing.</param>
        /// <param name="foot">Rows from the top to the line that the letters stand on.</param>
        /// <returns>Size of the font of the first line in rows; 0 when there is nothing to read.</returns>
        public static double Measure(float[,] ink, out double left, out double foot)
        {
            int h = ink.GetLength(0), w = ink.GetLength(1);
            left = foot = 0;
            double[] rows = new double[h];
            bool[] skip = new bool[w];
            for (int x = 0; x < w; x++)
            {
                // The borders of a table cell are no writing.
                int n = 0;
                for (int y = 0; y < h; y++)
                    if (ink[y, x] > Faint) n++;
                skip[x] = n >= 0.95 * h;
            }
            double most = 0;
            for (int y = 0; y < h; y++)
            {
                int run = 0, longest = 0;
                for (int x = 0; x < w; x++)
                {
                    if (!skip[x]) rows[y] += ink[y, x];
                    run = ink[y, x] > Faint ? run + 1 : 0;
                    longest = Math.Max(longest, run);
                }
                if (longest > Math.Max(0.5 * w, 1.2 * h)) rows[y] = 0;
                most = Math.Max(most, rows[y]);
            }
            if (most < 1) return 0;

            // The rows between the feet and the tops of the small letters have far more ink than those above and
            // below. A few rows, such as the one with all the serifs, stand out; the others say what is usual.
            List<double> inked = new List<double>();
            foreach (double r in rows)
                if (r > 0.03 * most) inked.Add(r);
            inked.Sort();
            double enough = 0.5 * inked[(int)(0.7 * (inked.Count - 1))];
            int first = 0, last = -1, tallest = 0;
            for (int turn = 0; turn < 2; turn++)
                for (int y = 0; y < h; y++)
                {
                    if (rows[y] < enough) continue;
                    int from = y, to = y;
                    for (; y < h && y - to <= 1 + (to - from + 1) / 4; y++)
                        if (rows[y] >= enough) to = y;
                    y = to;
                    if (turn == 0) tallest = Math.Max(tallest, to - from + 1);
                    else if (last < 0 && to - from + 1 >= 0.6 * tallest)
                    {
                        first = from;
                        last = to;
                    }
                }
            if (last - first < 2) return 0;
            int top = first;
            while (top > 0 && rows[top - 1] > 0.03 * most) top--;
            double head = first - Part(rows, first - 1, first, first - 2);
            foot = last + 1 + Part(rows, last + 1, last, last + 2);
            double body = foot - head, full = foot - top;
            for (int x = 0; x < w && left == 0; x++)
                if (!skip[x])
                    for (int y = top; y <= last; y++)
                        if (ink[y, x] > 0.3)
                        {
                            left = x;
                            break;
                        }
            // What rises well above the dense rows are the upper parts of letters such as h and t, so the dense rows are
            // the small letters. Accents on capitals do not reach that high.
            return full / body > 1.3 ? body / Small : body / Tall;
        }

        /// <summary>How much of a row at the edge belongs to the letters, judged by the rows on both sides.</summary>
        private static double Part(double[] rows, int edge, int inside, int outside)
        {
            if (edge < 0 || edge >= rows.Length) return 0;
            double o = outside < 0 || outside >= rows.Length ? 0 : rows[outside];
            return rows[inside] - o < 1e-6 ? 0 : Math.Max(0, Math.Min(1, (rows[edge] - o) / (rows[inside] - o)));
        }
    }
}
