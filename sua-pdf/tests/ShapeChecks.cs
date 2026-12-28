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
        internal static Dictionary<string, int> Inventory(PageModel m, ShapeItem skip, bool grows)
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
        internal static string Lost(Dictionary<string, int> old, Dictionary<string, int> now, out int more)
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

        /// <summary>Every shape of a page with what crops it.</summary>
        public static int List(string file, int page)
        {
            PdfDocument d = Checks.Load(file);
            PageModel m = PageParser.Parse(d, d.Pages[page]);
            Console.WriteLine("page box {0} turned by {1}", Place(m.Page.Box), m.Page.Rotate);
            foreach (ShapeItem s in m.Shapes)
                Console.WriteLine("{0} {1} in {2}{3}{4}{5}: all {6} | seen {7} | own clip {8}{9} | clip {10} | box {11}{12}", s.Z, s.Kind, s.Container.Path, s.Fill ? " fill" : "", s.Stroke ? " line " + Math.Round(Pen(s), 2) : "", s.Hidden ? " hidden" : "",
                    Place(s.Quad.Bounds), Place(s.Bounds), Place(s.State.OwnClip), s.State.Clips == null ? " none" : s.State.Clips.Plain ? " boxes" : " odd", Place(s.State.Clip), s.Container.HasBox ? Place(Quad.FromRect(s.Container.Box, s.Container.StartCtm).Bounds) : "none", s.Grip.IsUpright ? "" : " | turned");
            return 0;
        }

        public static int Run(string file, int maxPages)
        {
            PdfDocument d = Checks.Load(file);
            EmbeddedFonts fonts = new EmbeddedFonts(d);
            int bad = 0, edits = 0;
            for (int i = 0; i < d.Pages.Count && i < maxPages; i++)
            {
                PdfPage p = d.Pages[i];
                PageModel m = PageParser.Parse(d, p);
                page = p.Box.Inflate(-0.75);
                List<ShapeItem> pick = new List<ShapeItem>();
                foreach (ShapeKind k in Enum.GetValues(typeof(ShapeKind)))
                {
                    List<ShapeItem> all = m.Shapes.FindAll(s => s.Kind == k && !s.Hidden);
                    for (int n = 0; n < 3 && n < all.Count; n++) pick.Add(all[n * all.Count / Math.Min(3, all.Count)]);
                }
                foreach (ShapeItem s in pick)
                    for (int mode = 0; mode < 8; mode++)
                    {
                        // Nobody can take hold of something that cannot be seen.
                        if (mode >= 6 && s.Body.IsEmpty) continue;
                        if (s.Kind == ShapeKind.Annotation && (mode == 2 || mode == 3)) continue;
                        Quad pulled = new Quad();
                        string slipped = null;
                        Matrix move = mode >= 6 ? Pull(s, edits, mode == 7, out pulled, out slipped) : mode >= 4 ? Stretch(s, mode == 4 ? 1.4 : 0.6, mode == 4 ? 1 : 1.3) : mode != 1 ? Matrix.Identity : s.Kind == ShapeKind.Annotation ? Matrix.Translate(13, -7) : Matrix.RotateAt(20, s.Bounds.Center) * Matrix.Translate(13, -7);
                        bool moved = mode == 1 || mode >= 4;
                        PageEditor e = new PageEditor(m, null, fonts);
                        if (mode == 0) e.DeleteShape(s);
                        if (moved) e.ChangeShape(s, new LineChange { Move = move });
                        if (mode == 2) e.ChangeShape(s, new LineChange { Move = move, Color = 0x3366CC });
                        if (mode == 3) e.ChangeShape(s, new LineChange { Move = move, Alpha = 0.4 });
                        EditResult done = e.Apply();
                        ChangeSet c = done.Changes;
                        PageModel after = PageParser.Parse(d, p);
                        edits++;
                        int more;
                        string err = Lost(Inventory(m, s, moved), Inventory(after, null, false), out more);
                        // Annotations that belong together, such as a caret and the words it replaces, go together.
                        if (mode == 0 && s.Kind == ShapeKind.Annotation && err != null && err.StartsWith("Annotation", StringComparison.Ordinal)) err = null;
                        // A box that grows by a point or so shows a little more of what it cropped, such as half of a border.
                        if (moved && err != null && m.Shapes.TrueForAll(x => x == s || err != Key(x) || after.Shapes.Exists(y => y.Kind == x.Kind && Look(y) == Look(x) && Near(y.Bounds, x.Bounds, 2.1)))
                            && !err.StartsWith("text", StringComparison.Ordinal)) err = null;
                        if (err != null) err = "disturbed: " + err;
                        if (err == null && mode == 0 && more > 0) err = "still there";
                        if (err == null) err = slipped;
                        if (err == null && mode >= 4 && s.Kind != ShapeKind.Shading) err = Stretched(s, move, after);
                        if (err == null && mode >= 6 && s.Kind != ShapeKind.Annotation && s.Kind != ShapeKind.Shading) err = Boxed(s, done.FindShape(after), pulled, p.Box);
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

        /// <summary>Pulls at one of the handles, into any direction. The opposite side or corner has to stay.</summary>
        private static Matrix Pull(ShapeItem s, int seed, bool even, out Quad box, out string wrong)
        {
            Random r = new Random(seed);
            int h = r.Next(Stretching.Handles);
            Layer l = new Layer(s);
            double size = 0.4 * (l.Box.P2 - l.Box.P0).Length;
            Matrix move = Stretching.By(l, h, new PointD((2 * r.NextDouble() - 1) * size, (2 * r.NextDouble() - 1) * size), even, out box);
            PointD at = Stretching.Place(h), stay = l.Box.FromUnit.Apply(1 - at.X, 1 - at.Y), now = box.FromUnit.Apply(1 - at.X, 1 - at.Y);
            wrong = (stay - now).Length <= 1e-6 * (1 + stay.Length) ? null : "pulling handle " + h + " of " + Place(l.Box.Bounds) + " moves the other side from " + stay + " to " + now;
            return move;
        }

        /// <summary>The box around it has to be where the handle was let go.</summary>
        private static string Boxed(ShapeItem old, ShapeItem s, Quad box, RectD page)
        {
            RectD want = box.Bounds, on = want.Intersect(page);
            // What the edge of the page cuts off may come into view, and parts of a form may leave it.
            if (old.Body.IsEmpty || !page.Inflate(0.05).Contains(old.Extent) || (old.Kind == ShapeKind.Form && !page.Contains(want))) return null;
            if (on.IsEmpty || on.Width < 1 || on.Height < 1) return null;
            if (s == null) return "not found again at " + Place(want);
            Quad now = s.Grip;
            double near = 0.1 + 1e-3 * (want.Width + want.Height);
            // Hairlines are seen as wide as before, however large the drawing becomes.
            if (old.Stroke && Pen(old) < 0.2) near += 0.1 * (box.P2 - box.P0).Length / (old.Grip.P2 - old.Grip.P0).Length;
            if (box.IsUpright || !page.Contains(want)) return Near(now.Bounds.Intersect(page), on, near) ? null : "its box is " + Place(now.Bounds) + " instead of " + Place(want);
            for (int i = 0; i < 4; i++)
                if ((now[i] - box[i]).Length > near) return "corner " + i + " is at " + now[i] + " instead of " + box[i];
            return null;
        }

        /// <summary>Pulls at one side, or at a corner without keeping the proportions.</summary>
        private static Matrix Stretch(ShapeItem s, double x, double y)
        {
            Quad g = s.Grip;
            Matrix back;
            // Lines have no width that could change.
            if (!g.FromUnit.TryInvert(out back)) return Matrix.ScaleAt(x, y, s.Bounds.Center);
            return back * new Matrix(x, 0, 0, y, 0, 0) * g.FromUnit;
        }

        private static double Pen(ShapeItem s) { return s.Stroke ? s.State.LineWidth * Math.Sqrt(Math.Abs(s.State.Ctm.Det)) : 0; }

        /// <summary>By how much a line of this thickness is seen beside the outline; hairlines are never invisible.</summary>
        private static double Edge(ShapeItem s, double pen) { return s.Stroke ? Math.Max(0.1, pen / 2) : 0; }

        private static string Stretched(ShapeItem s, Matrix move, PageModel after)
        {
            Quad want = s.Quad.Transform(move);
            RectD all = want.Bounds, own = s.Quad.Bounds;
            if (s.Outline != null && !move.IsUpright)
            {
                // The box around a turned drawing is not the turned box around the drawing.
                all = RectD.Empty;
                foreach (PointD[] part in s.Outline)
                    foreach (PointD p in part) all.Add(move.Apply(p));
            }
            double near = 0.1 + 1e-4 * (all.Width + all.Height), pen = Pen(s) * PageEditor.Thicker(s, move);
            // Text around a point and the like keep their size in annotations.
            List<ShapeItem> there = after.Shapes.FindAll(x => x.Kind == s.Kind && (s.Kind == ShapeKind.Annotation ? Near(x.Bounds, Quad.FromRect(s.Bounds, move).Bounds, 1) : Near(x.Quad.Bounds, all, near)));
            if (there.Count == 0) return "not stretched to " + Place(all);
            if (s.Kind == ShapeKind.Annotation) return null;
            there = there.FindAll(x => (x.Quad.P0 - want.P0).Length < near && (x.Quad.P1 - want.P1).Length < near || s.Kind == ShapeKind.Path);
            if (there.Count == 0) return "turned or mirrored by stretching";
            if (s.Bounds.IsEmpty) return null;
            there = there.FindAll(x => Math.Abs(Pen(x) - pen) <= 0.01 * pen);
            if (there.Count == 0) return "the line became thicker or thinner";
            if (!move.IsUpright) return null;

            // What was visible still is, and nothing else, unless it lay beside the page.
            RectD least = Quad.FromRect(s.Bounds.Inflate(-Edge(s, Pen(s))), move).Bounds.Inflate(Edge(s, pen)).Intersect(page), cropped = Quad.FromRect(s.Bounds, move).Bounds.Intersect(page);
            if (least.IsEmpty && cropped.IsEmpty) return null;
            bool beside = !page.Inflate(0.05).Contains(own);
            foreach (ShapeItem x in there)
            {
                RectD b = x.Bounds.Intersect(page);
                if (beside ? b.Inflate(near + pen).Contains(least) : Near(b, least, near + pen) || Near(b, cropped, near)) return null;
            }
            return "what can be seen is " + Place(there[0].Bounds) + " instead of " + Place(least) + " or " + Place(cropped);
        }

        private static RectD page;

        private static bool Near(RectD a, RectD b) { return Near(a, b, 0.2 + 1e-4 * Math.Max(Math.Abs(b.X1), Math.Abs(b.Y1))); }

        private static bool Near(RectD a, RectD b, double t)
        {
            return Math.Abs(a.X0 - b.X0) < t && Math.Abs(a.Y0 - b.Y0) < t && Math.Abs(a.X1 - b.X1) < t && Math.Abs(a.Y1 - b.Y1) < t;
        }
    }
}
