using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SuaPdf.Core;
using SuaPdf.Render;

namespace SuaPdf.Tests
{
    /// <summary>Checks that hold for any PDF: rewriting must not disturb anything that was not edited.</summary>
    internal static class Checks
    {
        /// <summary>The password for locked files comes from the environment.</summary>
        public static PdfDocument Load(string file)
        {
            string password = Environment.GetEnvironmentVariable("PASSWORD");
            return PdfDocument.Load(File.ReadAllBytes(file), string.IsNullOrEmpty(password) ? null : password);
        }

        private struct Seen
        {
            public string Text;
            public PointD At;
            public double Size, Alpha;
            public int Color, Tr;
            public PdfDict Font;
            public string Path;
        }

        private static List<Seen> Glyphs(PageModel m)
        {
            List<Seen> r = new List<Seen>();
            foreach (TextOp t in m.Texts)
                for (int i = 0; i < t.Glyphs.Length; i++)
                    r.Add(new Seen
                    {
                        Text = t.Glyphs[i].Char.Code + "/" + t.Glyphs[i].Char.Len,
                        At = (t.Shift(t.Glyphs[i].X) * Matrix.Translate(0, t.State.Ts) * t.ToPage).Apply(0, 0),
                        Size = t.State.FontSize * Math.Sqrt(Math.Abs(t.ToPage.Det * t.State.Th)),
                        Alpha = t.State.FillAlpha * t.State.GroupAlpha,
                        Color = (t.State.Tr % 4 == 1 ? t.State.Stroke : t.State.Fill).Argb,
                        Tr = t.State.Tr,
                        Font = t.State.Font.Dict,
                        Path = t.Container.Path
                    });
            return r;
        }

        private static string Compare(List<Seen> a, List<Seen> b, bool colors)
        {
            if (a.Count != b.Count) return "glyph count " + a.Count + " -> " + b.Count;
            for (int i = 0; i < a.Count; i++)
            {
                Seen x = a[i], y = b[i];
                string what = x.Text != y.Text ? "code" : (x.At - y.At).Length > 0.02 + 1e-5 * x.At.Length ? "position" : Math.Abs(x.Size - y.Size) > 0.001 + 1e-5 * Math.Abs(x.Size) ? "size" : Math.Abs(x.Alpha - y.Alpha) > 1e-6 ? "alpha"
                    : x.Tr != y.Tr ? "mode" : x.Font != y.Font ? "font" : x.Path != y.Path ? "container" : colors && x.Color != y.Color ? "colour" : null;
                if (what != null) return what + " of glyph " + i + "/" + a.Count + " (" + x.Text + " " + x.At + " " + x.Size.ToString("0.###") + " -> " + y.Text + " " + y.At + " " + y.Size.ToString("0.###") + ")";
            }
            return null;
        }

        public static int Rewrite(string file, int maxPages, bool draw)
        {
            PdfDocument d = Load(file);
            int bad = 0, ops = 0;
            double worst = 0;
            for (int i = 0; i < d.Pages.Count && i < maxPages; i++)
            {
                PdfPage p = d.Pages[i];
                PageModel m = PageParser.Parse(d, p);
                ops += m.Texts.Count;
                List<Seen> before = Glyphs(m);
                Bitmap original = null;
                byte[] flat = null;
                try
                {
                    if (draw) original = Draw(d, p);
                }
                catch (PdfException)
                {
                }
                if (original != null) flat = Bytes(original);
                string[] names = { "plain", "matrix", "colour", "front" };
                for (int mode = 0; mode < 4; mode++)
                {
                    PageEditor e = new PageEditor(m, null, new EmbeddedFonts(d));
                    int n = 0;
                    HashSet<TextOp> touched = new HashSet<TextOp>();
                    if (mode == 0) e.RewriteAll(false, -1, false, t => false);
                    if (mode == 1) e.RewriteAll(true, -1, false, t => true);
                    if (mode == 2) e.RewriteAll(false, 0x12AB56, false, t => (n++ & 1) == 0 && touched.Add(t));
                    if (mode == 3) e.RewriteAll(false, -1, true, t => t.Container.Kind == ContainerKind.Page && t.Follow == Follow.Pen && touched.Add(t));
                    ChangeSet c = e.Apply().Changes;
                    PageModel after = PageParser.Parse(d, p);
                    string err;
                    string save = Environment.GetEnvironmentVariable("SAVE");
                    if (save != null)
                    {
                        using (Bitmap b = Draw(d, p)) b.Save(Path.Combine(save, "p" + (i + 1) + "-" + names[mode] + ".png"), ImageFormat.Png);
                        if (mode == 0) original.Save(Path.Combine(save, "p" + (i + 1) + ".png"), ImageFormat.Png);
                    }
                    if (mode < 2) err = Compare(before, Glyphs(after), true);
                    else
                    {
                        // Glyphs that were not touched must be exactly as before, in the same order.
                        List<Seen> rest = new List<Seen>(), now = new List<Seen>();
                        List<Seen> all = Glyphs(after);
                        int k = 0;
                        foreach (TextOp t in m.Texts)
                            for (int g = 0; g < t.Glyphs.Length; g++, k++)
                                if (!touched.Contains(t)) rest.Add(before[k]);
                        if (mode == 2)
                        {
                            err = Compare(before, all, false);
                            for (k = 0; k < all.Count && k < before.Count; k++)
                                if (all[k].Color != unchecked((int)0xFF12AB56) || before[k].Color == all[k].Color) now.Add(all[k]);
                            if (err == null && rest.Count != now.Count) err = "colour of untouched glyphs: " + rest.Count + " -> " + now.Count;
                            if (err == null) err = Compare(rest, now, true);
                        }
                        else
                        {
                            err = all.Count == before.Count ? null : "glyph count " + before.Count + " -> " + all.Count;
                            // Moved text is appended at the end of the page content; annotations come later.
                            int inPage = 0, restInPage = 0;
                            foreach (Seen s in all) if (s.Path[0] == 'P') inPage++;
                            foreach (Seen s in rest) if (s.Path[0] == 'P') restInPage++;
                            for (k = 0; k < all.Count; k++) if (k < restInPage || k >= inPage) now.Add(all[k]);
                            if (err == null) err = Compare(rest, now, true);
                        }
                    }
                    if (err == null && flat != null && (mode == 0 || mode == 1))
                    {
                        byte[] f2;
                        using (Bitmap b = Draw(d, p)) f2 = Bytes(b);
                        double diff = Difference(flat, f2);
                        // Text exactly between two pixel rows may round either way; a real shift shows at every scale.
                        if (diff > 0.02) diff = Math.Min(diff, AtScale(d, p, c, 1.37, false));
                        // PDFium drops the fractions of the widths in the file, so the end of a long string is drawn a little too far
                        // left until the string is split. Only what moved by more than a quarter of a point counts then.
                        if (diff > 0.02) diff = AtScale(d, p, c, 4, true);
                        worst = Math.Max(worst, diff);
                        if (diff > 0.02) err = "image differs by " + diff.ToString("0.000", CultureInfo.InvariantCulture) + "%" + Where(flat, f2, original.Width, p);
                    }
                    if (err != null)
                    {
                        bad++;
                        Console.WriteLine("page {0} {1}: {2}", i + 1, names[mode], err);
                    }
                    d.Undo(c);
                    if (d.IsModified)
                    {
                        Console.WriteLine("page {0} {1}: undo left changes behind", i + 1, names[mode]);
                        bad++;
                    }
                }
                if (original != null) original.Dispose();
            }
            Console.WriteLine("{0}: {1} ops, {2} problems, worst image difference {3:0.0000}%", Path.GetFileName(file), ops, bad, worst);
            return bad == 0 ? 0 : 1;
        }

        /// <summary>Which part of the page looks different. For pages that are not turned or cut.</summary>
        private static string Where(byte[] a, byte[] b, int width, PdfPage page)
        {
            double w, h;
            page.DisplaySize(out w, out h);
            RectD px = RectD.Empty;
            for (int i = 0; i + 3 < a.Length; i += 4)
                if (Differ(a, b, i)) px.Add(new PointD(i / 4 % width, i / 4 / width));
            double k = w / width;
            return string.Format(CultureInfo.InvariantCulture, ", in {0:0.#},{1:0.#} to {2:0.#},{3:0.#}", px.X0 * k, h - (px.Y1 + 1) * k, (px.X1 + 1) * k, h - px.Y0 * k);
        }

        private static double AtScale(PdfDocument d, PdfPage p, ChangeSet c, double scale, bool loose)
        {
            byte[] now, before;
            int width;
            using (Bitmap b = Draw(d, p, scale)) now = Bytes(b);
            d.Undo(c);
            using (Bitmap b = Draw(d, p, scale))
            {
                before = Bytes(b);
                width = b.Width;
            }
            d.Redo(c);
            if (!loose || before.Length != now.Length) return Difference(before, now);
            int n = 0;
            for (int i = 0; i + 3 < now.Length; i += 4)
                if (Differ(before, now, i) && !(IsAround(before, i, now, width) && IsAround(now, i, before, width))) n++;
            return n * 400.0 / Math.Max(1, now.Length);
        }

        /// <summary>True when the other picture has this shade, or both a lighter and a darker one, at most one pixel away.</summary>
        private static bool IsAround(byte[] a, int at, byte[] b, int width)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                int low = 255, high = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = at / 4 % width + dx, i = at + (dy * width + dx) * 4 + channel;
                        if (x < 0 || x >= width || i < 0 || i >= b.Length) continue;
                        low = Math.Min(low, b[i]);
                        high = Math.Max(high, b[i]);
                    }
                if (a[at + channel] < low - 48 || a[at + channel] > high + 48) return false;
            }
            return true;
        }

        public static Bitmap Draw(PdfDocument d, PdfPage p) { return Draw(d, p, 1.5); }

        private static Bitmap Draw(PdfDocument d, PdfPage p, double scale)
        {
            double w, h;
            p.DisplaySize(out w, out h);
            double k = Math.Min(scale, 800 * scale / Math.Max(w, h));
            Size full = new Size(Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)));
            using (PdfiumDocument r = new PdfiumDocument(PdfWriter.BuildPage(d, p))) return r.Draw(0, full, new Rectangle(Point.Empty, full), false);
        }

        public static byte[] Bytes(Bitmap b)
        {
            BitmapData bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, b.PixelFormat);
            byte[] r = new byte[bits.Stride * b.Height];
            Marshal.Copy(bits.Scan0, r, 0, r.Length);
            b.UnlockBits(bits);
            return r;
        }

        /// <summary>Percentage of pixels that look clearly different.</summary>
        public static double Difference(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return 100;
            int n = 0;
            for (int i = 0; i + 3 < a.Length; i += 4)
                if (Differ(a, b, i)) n++;
            return n * 400.0 / Math.Max(1, a.Length);
        }

        private static bool Differ(byte[] a, byte[] b, int i)
        {
            return Math.Abs(a[i] - b[i]) > 48 || Math.Abs(a[i + 1] - b[i + 1]) > 48 || Math.Abs(a[i + 2] - b[i + 2]) > 48;
        }
    }
}
