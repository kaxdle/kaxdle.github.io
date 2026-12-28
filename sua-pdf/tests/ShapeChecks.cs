using System;
using System.Collections.Generic;
using System.IO;
using SuaPdf.Core;

namespace SuaPdf.Tests
{
    /// <summary>Edits to overlays on arbitrary files: only the chosen object may change.</summary>
    internal static class ShapeChecks
    {
        private static bool Inside(Container c, Container of)
        {
            for (; c != null; c = c.Parent)
                if (c == of) return true;
            return false;
        }

        private static string Place(RectD b)
        {
            return b.IsEmpty ? "empty" : Math.Round(b.X0, 1) + " " + Math.Round(b.Y0, 1) + " " + Math.Round(b.X1, 1) + " " + Math.Round(b.Y1, 1);
        }

        /// <summary>Everything on the page except what belongs to <paramref name="skip"/>, with how often it occurs.</summary>
        private static Dictionary<string, int> Inventory(PageModel m, ShapeItem skip, bool grows)
        {
            Dictionary<string, int> r = new Dictionary<string, int>();
            foreach (ShapeItem s in m.Shapes)
                // The box around a moved object may have to grow.
                if (s != skip && (skip == null || ((skip.Content == null || !Inside(s.Container, skip.Content)) && (!grows || s.Content == null || !Inside(skip.Container, s.Content)))))
                    Count(r, Key(s));
            foreach (TextOp t in m.Texts)
                if (skip == null || skip.Content == null || !Inside(t.Container, skip.Content))
                    Count(r, "text " + t + " " + Place(t.Bounds) + " " + t.State.Fill.Argb.ToString("X") + " " + Math.Round(t.State.FillAlpha * t.State.GroupAlpha, 3));
            return r;
        }

        private static string Key(ShapeItem s) { return s.Kind + " " + Place(s.Bounds) + " " + Look(s); }

        private static string Look(ShapeItem s)
        {
            return (s.Fill ? s.State.Fill.Argb.ToString("X") : "-") + " " + (s.Stroke ? s.State.Stroke.Argb.ToString("X") : "-") + " " + Math.Round(s.State.FillAlpha * s.State.GroupAlpha, 3);
        }

        private static void Count(Dictionary<string, int> r, string k)
        {
            int n;
            r.TryGetValue(k, out n);
            r[k] = n + 1;
        }

        /// <summary>What <paramref name="now"/> lacks, and how many entries it has more.</summary>
        private static string Lost(Dictionary<string, int> old, Dictionary<string, int> now, out int more)
        {
            string lost = null;
            more = 0;
            foreach (KeyValuePair<string, int> kv in old)
            {
                int n;
                now.TryGetValue(kv.Key, out n);
                if (n < kv.Value) lost = lost ?? kv.Key;
            }
            foreach (KeyValuePair<string, int> kv in now)
            {
                int n;
                old.TryGetValue(kv.Key, out n);
                more += Math.Max(0, kv.Value - n);
            }
            return lost;
        }

        public static int Run(string file, int maxPages)
        {
            PdfDocument d = PdfDocument.Load(File.ReadAllBytes(file), Environment.GetEnvironmentVariable("PASSWORD"));
            EmbeddedFonts fonts = new EmbeddedFonts(d);
            int bad = 0, edits = 0;
            for (int i = 0; i < d.Pages.Count && i < maxPages; i++)
            {
                PdfPage p = d.Pages[i];
                PageModel m = PageParser.Parse(d, p);
                List<ShapeItem> pick = new List<ShapeItem>();
                foreach (ShapeKind k in Enum.GetValues(typeof(ShapeKind)))
                {
                    List<ShapeItem> all = m.Shapes.FindAll(s => s.Kind == k && !s.Hidden);
                    for (int n = 0; n < 3 && n < all.Count; n++) pick.Add(all[n * all.Count / Math.Min(3, all.Count)]);
                }
                foreach (ShapeItem s in pick)
                    for (int mode = 0; mode < 4; mode++)
                    {
                        if (s.Kind == ShapeKind.Annotation && mode > 1) continue;
                        Matrix move = mode != 1 ? Matrix.Identity : s.Kind == ShapeKind.Annotation ? Matrix.Translate(13, -7) : Matrix.RotateAt(20, s.Bounds.Center) * Matrix.Translate(13, -7);
                        PageEditor e = new PageEditor(m, null, fonts);
                        if (mode == 0) e.DeleteShape(s);
                        if (mode == 1) e.ChangeShape(s, move, -1, -1);
                        if (mode == 2) e.ChangeShape(s, move, 0x3366CC, -1);
                        if (mode == 3) e.ChangeShape(s, move, -1, 0.4);
                        ChangeSet c = e.Apply().Changes;
                        PageModel after = PageParser.Parse(d, p);
                        edits++;
                        int more;
                        string err = Lost(Inventory(m, s, mode == 1), Inventory(after, null, false), out more);
                        // Annotations that belong together, such as a caret and the words it replaces, go together.
                        if (mode == 0 && s.Kind == ShapeKind.Annotation && err != null && err.StartsWith("Annotation", StringComparison.Ordinal)) err = null;
                        // A box that grows by a point or so shows a little more of what it cropped, such as half of a border.
                        if (mode == 1 && err != null && m.Shapes.TrueForAll(x => x == s || err != Key(x) || after.Shapes.Exists(y => y.Kind == x.Kind && Look(y) == Look(x) && Near(y.Bounds, x.Bounds, 2.1)))
                            && !err.StartsWith("text", StringComparison.Ordinal)) err = null;
                        if (err != null) err = "disturbed: " + err;
                        if (err == null && mode == 0 && more > 0) err = "still there";
                        if (err == null && mode == 1 && s.Kind != ShapeKind.Shading)
                        {
                            RectD want = s.Kind == ShapeKind.Annotation ? Quad.FromRect(s.Bounds, move).Bounds : s.Quad.Transform(move).Bounds;
                            // The box of a turned outline is smaller than its turned box, but has roughly the same centre.
                            double slip = 0.3 + 0.2 * (want.Width + want.Height);
                            if (!after.Shapes.Exists(x => x.Kind == s.Kind && (x.Bounds.Center - want.Center).Length < slip && want.Inflate(1).Contains(x.Bounds) || (x.Quad.Bounds.Center - want.Center).Length < slip)) err = "not at the new place " + Place(want);
                        }
                        if (err == null && mode == 2 && s.Kind == ShapeKind.Path && !after.Shapes.Exists(x => x.Kind == s.Kind && Near(x.Bounds, s.Bounds) && (!s.Fill || x.State.Fill.Argb == unchecked((int)0xFF3366CC)) && (!s.Stroke || x.State.Stroke.Argb == unchecked((int)0xFF3366CC)))) err = "colour not changed";
                        if (err == null && mode == 3 && !after.Shapes.Exists(x => x.Kind == s.Kind && Near(x.Bounds, s.Bounds) && Math.Abs(x.State.FillAlpha - 0.4) < 1e-6)) err = "opacity not changed";
                        if (err != null)
                        {
                            bad++;
                            Console.WriteLine("page {0} mode {1} {2} {3} in {4}: {5}", i + 1, mode, s.Kind, Place(s.Bounds), s.Container.Path, err);
                        }
                        d.Undo(c);
                        if (d.IsModified)
                        {
                            bad++;
                            Console.WriteLine("undo left changes");
                        }
                    }

                // Rubber and cover: text inside the box goes, everything else stays.
                RectD box = new RectD(p.Box.X0 + p.Box.Width * 0.2, p.Box.Y0 + p.Box.Height * 0.3, p.Box.X0 + p.Box.Width * 0.7, p.Box.Y0 + p.Box.Height * 0.6);
                PageEditor er = new PageEditor(m, null, fonts);
                int erased = er.EraseText(q => box.Contains(q));
                er.AddCover(Quad.FromRect(box, Matrix.Identity), 0xFFFFFF);
                ChangeSet cs = er.Apply().Changes;
                PageModel gone = PageParser.Parse(d, p);
                edits++;
                int before = 0, now = 0, left = 0;
                foreach (TextOp t in m.Texts) before += t.Glyphs.Length;
                foreach (TextOp t in gone.Texts)
                    for (int g = 0; g < t.Glyphs.Length; g++)
                    {
                        now++;
                        if (box.Contains(t.GlyphBox(g).Center)) left++;
                    }
                if (now != before - erased || left > 0 || gone.Shapes.Count != m.Shapes.Count + 1)
                {
                    bad++;
                    Console.WriteLine("page {0} erase: {1} glyphs, {2} erased, {3} remain, {4} still inside, shapes {5} -> {6}", i + 1, before, erased, now, left, m.Shapes.Count, gone.Shapes.Count);
                }
                d.Undo(cs);
            }
            Console.WriteLine("{0}: {1} edits, {2} problems", Path.GetFileName(file), edits, bad);
            return bad == 0 ? 0 : 1;
        }

        private static bool Near(RectD a, RectD b) { return Near(a, b, 0.2 + 1e-4 * Math.Max(Math.Abs(b.X1), Math.Abs(b.Y1))); }

        private static bool Near(RectD a, RectD b, double t)
        {
            return Math.Abs(a.X0 - b.X0) < t && Math.Abs(a.Y0 - b.Y0) < t && Math.Abs(a.X1 - b.X1) < t && Math.Abs(a.Y1 - b.Y1) < t;
        }
    }
}
