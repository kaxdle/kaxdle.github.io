using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SuaPdf.Core;

namespace SuaPdf.Tests
{
    /// <summary>
    /// Works on a file the way the window does: previews that are dropped or kept, undo and redo, the same change
    /// on every page, saving, and finding what lies under the mouse.
    /// </summary>
    internal static class SessionChecks
    {
        private static int bad, checks;

        private static void Expect(bool ok, string what, params object[] args)
        {
            checks++;
            if (ok) return;
            bad++;
            if (bad < 12) Console.WriteLine(what, args);
        }

        /// <summary>Everything that decides how a page looks.</summary>
        private static string Look(EditSession s, int page)
        {
            int version;
            byte[] b = s.PageFile(page, out version);
            StringBuilder t = new StringBuilder();
            using (MD5 md = MD5.Create()) t.Append(BitConverter.ToString(md.ComputeHash(b)));
            foreach (TextLine l in s.Model(page).Lines) t.Append('\n').Append(l.Text);
            return t.ToString();
        }

        private static string[] Look(EditSession s, int[] pages) { return Array.ConvertAll(pages, delegate(int p) { return Look(s, p); }); }

        private static bool Same(string[] a, string[] b)
        {
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        public static int Run(string file, int most)
        {
            string password = Environment.GetEnvironmentVariable("PASSWORD");
            byte[] data = File.ReadAllBytes(file);
            EditSession s = new EditSession(file, data, string.IsNullOrEmpty(password) ? null : password, EditChecks.Library);
            int[] pages = new int[Math.Min(most, s.PageCount)];
            for (int i = 0; i < pages.Length; i++) pages[i] = i;
            foreach (int p in pages)
            {
                Pick(s.Model(p));
                Order(s.Model(p));
                Through(s, p, s.Model(p));
            }

            Random r = new Random(7);
            string[] first = Look(s, pages);
            Expect(!s.IsDirty && s.UndoLabel == null && s.RedoLabel == null, "a fresh file is dirty");
            List<string[]> states = new List<string[]> { first };
            List<string> labels = new List<string>();
            foreach (int p in pages)
                for (int k = 0; k < 3; k++)
                {
                    PageModel m = s.Model(p);
                    List<TextLine> lines = m.Lines.FindAll(delegate(TextLine l) { return !l.Hidden && l.Text.Trim().Length > 2 && !l.Invisible; });
                    if (lines.Count == 0) break;
                    TextLine line = lines[r.Next(lines.Count)];
                    string[] before = Look(s, pages);
                    int version = s.Version(p);
                    // As when someone types: every letter is a new preview that replaces the last one.
                    s.Preview(m, delegate(PageEditor e) { e.ChangeLine(line, new LineChange { Text = "Thử" }); });
                    Expect(s.IsDirty && s.HasPending && s.Version(p) != version, "page {0}: the preview does not show", p + 1);
                    s.Preview(m, delegate(PageEditor e) { e.DeleteLine(line); });
                    s.Drop();
                    Expect(!s.HasPending && Same(before, Look(s, pages)), "page {0}: dropping a preview does not restore the page", p + 1);
                    Expect(s.Model(p) == m, "page {0}: the model from before the preview is gone", p + 1);
                    string label = "bước " + labels.Count;
                    Matrix move = Matrix.Translate(3, -2);
                    EditResult done = s.Do(m, label, delegate(PageEditor e)
                    {
                        if (k == 0) e.ChangeLine(line, new LineChange { Text = line.Text.Trim() + " đã sửa" });
                        else if (k == 1) e.ChangeLine(line, new LineChange { Move = move });
                        else e.DeleteLine(line);
                    });
                    if (done.Changes.IsEmpty) continue;
                    labels.Add(label);
                    states.Add(Look(s, pages));
                    Expect(s.UndoLabel == label && s.RedoLabel == null && s.IsDirty, "page {0}: wrong history", p + 1);
                    if (k == 1)
                    {
                        Layer now = Picking.Moved(s.Model(p), line, move);
                        // It may have come so close to other text that they form one line now.
                        Expect(now != null && Within(line.Text, now.Line.Text), "page {0}: '{1}' is not found after it was moved, but '{2}'", p + 1, line.Text, now == null ? "nothing" : now.Line.Text);
                    }
                }
            for (int i = labels.Count; i > 0; i--)
            {
                Expect(s.UndoLabel == labels[i - 1], "undo is called {0} instead of {1}", s.UndoLabel, labels[i - 1]);
                s.Undo();
                Expect(Same(states[i - 1], Look(s, pages)), "undo {0} does not give the state before", i);
            }
            Expect(!s.IsDirty && s.Undo() == null, "still dirty after everything was undone");
            for (int i = 1; i <= labels.Count; i++)
            {
                s.Redo();
                Expect(Same(states[i], Look(s, pages)), "redo {0} does not give the state after", i);
            }
            Expect(s.Redo() == null, "there is more to redo than was undone");

            // Stopping in the middle of a change to all pages leaves nothing behind.
            string[] end = Look(s, pages);
            int seen = 0;
            int n = s.Everywhere("x", delegate(int page, PageModel m, PageEditor e)
            {
                foreach (TextLine l in m.Lines) e.DeleteLine(l);
                return m.Lines.Count > 0;
            }, delegate(int page) { return seen++ < 1; }, new List<string>());
            Expect((n == -1 || s.PageCount < 2) && (s.PageCount < 2 || Same(end, Look(s, pages))), "a stopped change to all pages leaves traces");
            if (n > 0) s.Undo();

            if (labels.Count > 0)
            {
                string to = Path.Combine(Path.GetTempPath(), "suapdf-" + Guid.NewGuid().ToString("N") + ".pdf");
                try
                {
                    File.WriteAllText(to, "old");
                    s.Save(to);
                    Expect(!s.IsDirty && s.Path == to, "dirty after saving");
                    s.Undo();
                    Expect(s.IsDirty, "not dirty after undoing what was saved");
                    s.Redo();
                    Expect(!s.IsDirty, "dirty although it is as it was saved");
                    EditSession again = new EditSession(to, File.ReadAllBytes(to), string.IsNullOrEmpty(password) ? null : password, EditChecks.Library);
                    foreach (int p in pages)
                    {
                        string a = EditChecks.Lines(s.Model(p)), b = EditChecks.Lines(again.Model(p));
                        Expect(a == b, "page {0} reads differently after saving", p + 1);
                    }
                }
                finally
                {
                    File.Delete(to);
                }
            }
            Console.WriteLine("{0}: {1} checks, {2} problems", Path.GetFileName(file), checks, bad);
            return bad == 0 ? 0 : 1;
        }

        /// <summary>Whether all letters of a text are in another one, in the same order.</summary>
        private static bool Within(string part, string whole)
        {
            int at = -1;
            foreach (char c in part)
                if (c != ' ' && (at = whole.IndexOf(c, at + 1)) < 0) return false;
            return true;
        }

        /// <summary>The Tab key goes from line to line, also from the place of a line that is not there any more.</summary>
        private static void Order(PageModel m)
        {
            int page = m.Page.Index + 1;
            List<TextLine> all = ReadingOrder.Of(m);
            HashSet<TextLine> seen = new HashSet<TextLine>(all);
            Expect(seen.Count == all.Count, "page {0}: a line comes twice in the order", page);
            foreach (TextLine l in m.Lines)
                Expect(l.Hidden || l.Text.Trim().Length == 0 || seen.Contains(l) || l.Twins.Exists(seen.Contains), "page {0}: '{1}' is not in the order", page, l.Text);
            Matrix d = m.Page.ToDisplay;
            for (int i = 1; i < all.Count; i++)
            {
                PointD a = d.Apply(all[i - 1].Origin), b = d.Apply(all[i].Origin);
                double level = 0.4 * Math.Max(all[i - 1].Size, all[i].Size) + 1e-6;
                Expect(b.Y > a.Y - level && (b.X >= a.X || b.Y > a.Y), "page {0}: '{1}' comes after '{2}'", page, all[i].Text, all[i - 1].Text);
            }
            for (int i = 0; i < all.Count; i += 1 + all.Count / 50)
            {
                TextLine l = all[i];
                List<TextLine> with = ReadingOrder.Of(m, l.Origin, l.Size);
                int at = with.IndexOf(null), other = at < 0 ? -1 : with.FindIndex(delegate(TextLine x) { return x == l; });
                bool near = at >= 0;
                for (int k = Math.Min(at, other) + 1; near && k < Math.Max(at, other); k++) near = with[k] != null && (with[k].Origin - l.Origin).Length < 1e-6;
                with.Remove(null);
                bool same = with.Count == all.Count;
                for (int k = 0; same && k < all.Count; k++) same = with[k] == all[k] || (with[k].Origin - all[k].Origin).Length < 1e-6;
                Expect(near && same, "page {0}: the place of '{1}' is not found again", page, l.Text);
            }
        }

        /// <summary>What is laid over the faded page has every letter of it.</summary>
        private static void Through(EditSession s, int page, PageModel m)
        {
            int version, letters = 0, drawn = 0;
            foreach (TextOp t in m.Texts)
                if (!t.Hidden) letters += t.Glyphs.Length;
            PdfDocument d = PdfDocument.Load(s.TextFile(page, 0xD9480F, 0x1D4ED8, out version), null);
            foreach (TextOp t in PageParser.Parse(d, d.Pages[0]).Texts) drawn += t.Glyphs.Length;
            Expect(letters == drawn, "page {0}: {1} of {2} letters are there when looking through", page + 1, drawn, letters);
        }

        /// <summary>Everything that can be seen can also be clicked.</summary>
        private static void Pick(PageModel m)
        {
            int page = m.Page.Index + 1;
            foreach (TextLine l in m.Lines)
            {
                double a, b;
                if (l.Hidden || !l.Ink(out a, out b)) continue;
                // The middle of the first letter; the middle of the line may be a gap.
                Cluster c = l.Clusters.Find(delegate(Cluster x) { return !x.IsGap && x.Text.Trim().Length > 0; });
                if (c.Text == null) continue;
                PointD at = l.At((c.S0 + c.S1) / 2, (l.Ascent + l.Descent) / 2);
                List<Layer> here = Picking.At(m, at, 1);
                Layer found = here.Find(delegate(Layer x) { return x.Line != null && (x.Line == l || x.Line.Twins.Contains(l)); });
                Expect(found != null, "page {0}: '{1}' cannot be clicked", page, l.Text);
                if (found == null) continue;
                Layer best = Picking.Best(m, here, true);
                Expect(best != null && (l.Invisible || (best.Line != null && !best.Line.Invisible)), "page {0}: a click on '{1}' picks {2}", page, l.Text, best == null ? "nothing" : best.Line != null ? "'" + best.Line.Text + "'" : best.Shape.Kind.ToString());
                // Clicking on goes through all layers and comes back.
                Layer walk = here[0];
                HashSet<Layer> visited = new HashSet<Layer>();
                for (int i = 0; i < here.Count; i++)
                {
                    visited.Add(walk);
                    walk = Picking.Next(here, walk);
                }
                Expect(visited.Count == here.Count && walk.Is(here[0]), "page {0}: clicking on does not reach every layer", page);
                Layer same = Picking.Moved(m, l, Matrix.Identity);
                Expect(same != null && same.Line.Text == l.Text, "page {0}: '{1}' is mistaken for '{2}'", page, l.Text, same == null ? "nothing" : same.Line.Text);
                int pos = 0;
                for (int i = 0; i < l.Clusters.Count; i++)
                {
                    Cluster k = l.Clusters[i];
                    double tenth = (k.S1 - k.S0) / 10;
                    // Where letters overlap, the edge of another one may be nearer. The end of the letter before is the same place in the text.
                    double click = k.S0 + tenth, near = tenth + 0.011 * l.Size;
                    bool alone = tenth > 0.01;
                    for (int j = 0; j < l.Clusters.Count; j++)
                        if (j != i) alone &= Math.Abs(l.Clusters[j].S0 - click) > near && (j == i - 1 || Math.Abs(l.Clusters[j].S1 - click) > near);
                    if (alone)
                    {
                        int left = Picking.CaretFor(l, l.At(click, 0));
                        Expect(Math.Abs(l.CaretAt(left) - k.S0) < Math.Abs(tenth) * 5, "page {0}: a click before '{1}' in '{2}' puts the caret at {3} instead of {4}", page, k.Text, l.Text, left, pos);
                    }
                    pos += k.Text.Length;
                }
            }
            foreach (ShapeItem s in m.Shapes)
            {
                if (s.Hidden || s.Body.IsEmpty) continue;
                Layer same = Picking.Moved(m, s, Matrix.Identity);
                Expect(same != null && same.Shape.Kind == s.Kind && Math.Abs(same.Shape.Bounds.X0 - s.Bounds.X0) < 0.01 && Math.Abs(same.Shape.Bounds.Y1 - s.Bounds.Y1) < 0.01, "page {0}: a shape is mistaken for another one", page);
                if (s.Kind == ShapeKind.Image)
                    Expect(Picking.At(m, s.Body.Intersect(m.Page.Box).Center, 1).Exists(delegate(Layer x) { return x.Shape == s; }) || !s.Body.Intersect(m.Page.Box).Contains(s.Quad.Center), "page {0}: a picture cannot be clicked", page);
            }
        }
    }
}
