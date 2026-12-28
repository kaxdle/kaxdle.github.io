using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using SuaPdf.Core;
using SuaPdf.Render;

namespace SuaPdf.Tests
{
    /// <summary>
    /// Reads size and foot line of text off pictures of pages and compares them with what the file says.
    /// Four in five have to be nearly right.
    /// </summary>
    internal static class InkChecks
    {
        public static int Run(string file, int most, double[] scales)
        {
            int all = 0, good = 0;
            PdfDocument d = Checks.Load(file);
            for (int p = 0; p < Math.Min(most, d.Pages.Count); p++)
            {
                PageModel m = PageParser.Parse(d, d.Pages[p]);
                double w, h;
                m.Page.DisplaySize(out w, out h);
                foreach (double k in scales)
                {
                    Size full = new Size((int)Math.Ceiling(w * k), (int)Math.Ceiling(h * k));
                    if (full.Width > 6000 || full.Height > 6000) continue;
                    using (PagePicture pic = new PagePicture(PdfWriter.BuildPage(d, m.Page), null))
                    using (Bitmap b = pic.Draw(full, new Rectangle(Point.Empty, full)))
                        foreach (TextLine l in m.Lines)
                        {
                            double from, to;
                            if (l.Hidden || l.Covered || l.Invisible || l.Vertical || l.Text.Trim().Length < 2 || l.Broken.Length > 0 || !l.Ink(out from, out to)) continue;
                            Matrix t = m.Page.ToDisplay * new Matrix(k, 0, 0, k, 0, 0);
                            RectD r = l.Slice(from, to).Transform(t).Bounds;
                            PointD o = t.Apply(l.At(from, 0)), u = t.Apply(l.At(to, 0));
                            double size = l.Size * k;
                            if (Math.Abs(o.Y - u.Y) > 0.5 || u.X < o.X || size < 8) continue;
                            // Only text that stands alone, as it does in an area that someone draws around it.
                            Rectangle a = Rectangle.Intersect(Rectangle.FromLTRB((int)r.X0 - 3, (int)(o.Y - 1.15 * size), (int)r.X1 + 4, (int)(o.Y + 0.35 * size) + 1), new Rectangle(Point.Empty, full));
                            if (a.Width < 5 || a.Height < 5) continue;
                            bool alone = true;
                            foreach (TextLine x in m.Lines)
                                if (x != l && !x.Hidden && !x.Invisible) alone &= !Rectangle.Round(Box(x.Box.Transform(t).Bounds)).IntersectsWith(a);
                            foreach (ShapeItem x in m.Shapes)
                                if (!x.Hidden) alone &= !Rectangle.Round(Box(x.Bounds.IsEmpty ? x.Bounds : Bounds(x.Bounds, t))).IntersectsWith(a);
                            if (!alone) continue;
                            int paper = Paper(b, a), black = paper;
                            for (int y = a.Top; y < a.Bottom; y++)
                                for (int x = a.Left; x < a.Right; x++)
                                    if (Math.Abs(Light(b.GetPixel(x, y)) - paper) > Math.Abs(black - paper)) black = Light(b.GetPixel(x, y));
                            if (Math.Abs(black - paper) < 60) continue;
                            float[,] ink = new float[a.Height, a.Width];
                            int top = int.MaxValue, bottom = 0;
                            for (int y = 0; y < a.Height; y++)
                                for (int x = 0; x < a.Width; x++)
                                {
                                    ink[y, x] = (Light(b.GetPixel(a.X + x, a.Y + y)) - paper) / (float)(black - paper);
                                    if (ink[y, x] < 0.3) continue;
                                    top = Math.Min(top, y);
                                    bottom = Math.Max(bottom, y);
                                }
                            double left, foot, got = InkLine.Measure(ink, out left, out foot);
                            double old = (bottom - top + 1) / 0.93;
                            all++;
                            if (Math.Abs(got / size - 1) < 0.16 && Math.Abs(foot + a.Y - o.Y) < 0.12 * size) good++;
                            string s = l.Text.Trim();
                            string sort = s == s.ToUpperInvariant() ? s == s.ToLowerInvariant() ? "digits" : "capitals" : "mixed";
                            Console.WriteLine("INK\t{0}\t{1:0.00}\t{2:0.000}\t{3:0.000}\t{4:0.000}\t{5:0.000}\t{6}\t{7}", sort, k, got / size, old / size, (foot + a.Y - o.Y) / size, size, l.Font.Name, s.Length > 40 ? s.Substring(0, 40) : s);
                        }
                }
            }
            Console.WriteLine("{0}: size and place right for {1} of {2} lines", Path.GetFileName(file), good, all);
            return good >= 0.8 * all ? 0 : 1;
        }

        private static RectangleF Box(RectD r) { return r.IsEmpty ? RectangleF.Empty : RectangleF.FromLTRB((float)r.X0, (float)r.Y0, (float)r.X1, (float)r.Y1); }

        private static RectD Bounds(RectD r, Matrix t)
        {
            RectD n = RectD.Empty;
            n.Add(t.Apply(r.X0, r.Y0));
            n.Add(t.Apply(r.X1, r.Y0));
            n.Add(t.Apply(r.X1, r.Y1));
            n.Add(t.Apply(r.X0, r.Y1));
            return n;
        }

        /// <summary>The most common brightness in an area.</summary>
        private static int Paper(Bitmap b, Rectangle a)
        {
            int[] n = new int[256];
            int best = 0;
            for (int y = a.Top; y < a.Bottom; y++)
                for (int x = a.Left; x < a.Right; x++)
                {
                    int v = Light(b.GetPixel(x, y));
                    if (++n[v] > n[best]) best = v;
                }
            return best;
        }

        private static int Light(Color c) { return (c.R * 299 + c.G * 587 + c.B * 114) / 1000; }
    }
}
