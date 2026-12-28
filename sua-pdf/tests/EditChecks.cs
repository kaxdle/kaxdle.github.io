using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SuaPdf.Core;

namespace SuaPdf.Tests
{
    /// <summary>Real edits on arbitrary files. Whatever was not edited has to stay exactly where and how it was.</summary>
    internal static class EditChecks
    {
        private static FontLibrary library;

        public static FontLibrary Library { get { return library ?? (library = new FontLibrary(FontLibrary.DefaultFolders)); } }

        private struct Mark
        {
            public string Key;
            public PointD At;
        }

        private static List<Mark> Marks(PageModel m, ICollection<TextLine> without)
        {
            HashSet<string> skip = new HashSet<string>();
            Dictionary<TextOp, HashSet<int>> gone = new Dictionary<TextOp, HashSet<int>>();
            foreach (TextLine l in without)
                foreach (LineGlyph g in l.Glyphs)
                {
                    HashSet<int> s;
                    if (!gone.TryGetValue(g.Op, out s)) gone[g.Op] = s = new HashSet<int>();
                    s.Add(g.Index);
                }
            List<Mark> r = new List<Mark>();
            foreach (TextOp t in m.Texts)
            {
                HashSet<int> s;
                gone.TryGetValue(t, out s);
                GState st = t.State;
                string style = "/" + st.Fill.Argb.ToString("X") + "/" + st.Stroke.Argb.ToString("X") + "/" + st.Tr + "/" + Math.Round(st.FillAlpha * st.GroupAlpha, 4) + "/"
                    + Math.Round(st.FontSize * Math.Sqrt(Math.Abs(t.ToPage.Det * st.Th)), 2) + "/" + st.Font.Name + "/" + t.Container.Kind;
                for (int i = 0; i < t.Glyphs.Length; i++)
                    if (s == null || !s.Contains(i))
                        r.Add(new Mark { Key = t.Glyphs[i].Char.Code + style, At = (t.Shift(t.Glyphs[i].X) * Matrix.Translate(0, st.Ts) * t.ToPage).Apply(0, 0) });
            }
            return r;
        }

        /// <summary>Checks that the old glyphs are still there in the same order; returns the number of new ones, or -1.</summary>
        private static int NewGlyphs(List<Mark> old, List<Mark> now, out string missing)
        {
            int k = 0;
            foreach (Mark m in now)
                if (k < old.Count && old[k].Key == m.Key && (old[k].At - m.At).Length < 0.03 + 1e-5 * m.At.Length) k++;
            missing = k < old.Count ? "glyph " + k + "/" + old.Count + " " + old[k].Key + " at " + old[k].At : null;
            return k < old.Count ? -1 : now.Count - old.Count;
        }

        private static List<TextLine> Pick(PageModel m, int count, int seed)
        {
            List<TextLine> all = new List<TextLine>(), r = new List<TextLine>();
            foreach (TextLine l in m.Lines)
                if (l.Text.Trim().Length >= 4 && !l.Hidden && !Unknown(l.Text)) all.Add(l);
            for (int i = 0; i < count && all.Count > 0; i++)
            {
                seed = unchecked(seed * 1103515245 + 12345);
                int k = (int)((uint)seed / 65536 % all.Count);
                r.Add(all[k]);
                all.RemoveAt(k);
            }
            return r;
        }

        /// <summary>Glyphs without a known character get numbers in order of appearance, so they cannot be compared.</summary>
        private static bool Unknown(string s)
        {
            foreach (char c in s)
                if (PdfFont.IsPlaceholder(c)) return true;
            return false;
        }

        private static string Replace(string s, string with)
        {
            int a = s.Length / 3, b = Math.Min(s.Length, a + Math.Max(1, s.Length / 4));
            if (a > 0 && char.IsLowSurrogate(s[a])) a--;
            if (b < s.Length && char.IsLowSurrogate(s[b])) b++;
            return s.Substring(0, a) + with + s.Substring(b);
        }

        /// <summary>The Linux font, or the one that Windows has in its place.</summary>
        private static FontFace Installed(string linux, string windows, bool bold)
        {
            FontFace f = Library.Find(linux, bold, false) ?? Library.Find(windows, bold, false);
            if (f == null) throw new InvalidOperationException("Neither " + linux + " nor " + windows + " is installed");
            return f;
        }

        public static int Run(string file, int maxPages, string save)
        {
            PdfDocument d = Checks.Load(file);
            FontFace serif = Installed("Liberation Serif", "Times New Roman", true), sans = Installed("Liberation Sans", "Arial", false);
            EmbeddedFonts fonts = new EmbeddedFonts(d);
            int bad = 0, edits = 0;
            List<string> expected = new List<string>();
            for (int i = 0; i < d.Pages.Count && i < maxPages; i++)
            {
                PdfPage p = d.Pages[i];
                int baseline = d.ChangeCount;
                for (int kind = 0; kind < 10; kind++)
                {
                    PageModel m = PageParser.Parse(d, p);
                    foreach (TextLine l in Pick(m, 2, i * 100 + kind))
                    {
                        PageEditor e = new PageEditor(m, Library, fonts);
                        LineChange c = new LineChange();
                        string text = l.Text;
                        if (kind == 0) c.Text = text = Replace(l.Text, l.Text.Substring(0, 3) + "123");
                        if (kind == 1) c.Text = text = Replace(l.Text, "Tiếng Việt đẹp");
                        if (kind == 2) c.Move = Matrix.RotateAt(33, l.At(l.End / 2, 0)) * Matrix.Translate(7, -11);
                        if (kind == 3)
                        {
                            c.Color = 0x1F6FEB;
                            c.Alpha = 0.6;
                        }
                        if (kind == 4) text = "";
                        if (kind == 5) c.Font = serif;
                        if (kind == 6)
                        {
                            c.ToFront = true;
                            c.Text = text = l.Text + " xyz";
                        }
                        if (kind == 7)
                        {
                            c.Text = text = l.Text + l.Text;
                            c.FitWidth = true;
                            c.Move = Matrix.ScaleAt(1.3, l.Origin);
                        }
                        if (kind == 8) c.Respace = true;
                        if (kind == 9)
                        {
                            TextLine like = Pick(m, 1, i * 31 + 7)[0];
                            if (like.Vertical != l.Vertical) continue;
                            c.Own = m.FontOf(like.First);
                            c.Move = Matrix.ScaleAt(like.Size / l.Size, l.Origin);
                        }
                        Edge keep = kind == 4 ? Edge.Start : Alignment.Guess(m, l);
                        if (kind == 4) e.DeleteLine(l);
                        else e.ChangeLine(l, c);
                        EditResult r = e.Apply();
                        PageModel after = PageParser.Parse(d, p);
                        List<TextLine> own = new List<TextLine>(l.Twins);
                        own.Add(l);
                        string err;
                        int fresh = NewGlyphs(Marks(m, own), Marks(after, new TextLine[0]), out err);
                        edits++;
                        if (err != null) err = "disturbed: " + err;
                        else if (kind == 4 ? fresh != 0 : fresh <= 0) err = "new glyphs: " + fresh;
                        TextLine found = r.FindLine(after);
                        if (err == null && kind != 4)
                        {
                            if (found == null) err = "edited line not found";
                            else if (Squash(found.Text).IndexOf(Squash(text), StringComparison.Ordinal) < 0) err = "text is '" + found.Text + "'";
                            else if (kind == 2 && Turn(found.Angle - l.Angle - 33) > 0.1) err = "angle " + found.Angle;
                            else if (kind == 3 && (found.Color.Argb != unchecked((int)0xFF1F6FEB) || Math.Abs(found.First.State.FillAlpha - 0.6) > 1e-6)) err = "colour " + found.Color.Argb.ToString("X") + " " + found.First.State.FillAlpha;
                            else if (kind == 5 && serif.Has(Squash(text)) && !found.Glyphs.Exists(g => g.Op.State.Font.Name.StartsWith(serif.Family.Replace(" ", ""), StringComparison.Ordinal))) err = "font " + found.Font.Name;
                            else if (kind != 2 && kind != 7 && kind != 9) err = Edges(l, found, text, keep);
                            else if (kind == 7 && found.Text == text && found.End - found.Start > (l.End - l.Start) * 1.3 * 1.01) err = "width " + (found.End - found.Start) + " of " + (l.End - l.Start) * 1.3;
                        }
                        if (err == null && kind != 4 && CutOff(l, p.Box) == null) err = CutOff(found, p.Box);
                        if (err != null)
                        {
                            bad++;
                            Console.WriteLine("page {0} kind {1} '{2}' -> '{3}': {4}{5}", i + 1, kind, l.Text, text, err, r.Notes.Count > 0 ? " [" + string.Join("; ", r.Notes) + "]" : "");
                        }
                        d.Undo(r.Changes);
                        if (d.ChangeCount != baseline)
                        {
                            bad++;
                            Console.WriteLine("undo left changes");
                        }
                    }
                }
                if (save == null) continue;
                // For the saved file, keep a chain of edits on top of each other.
                for (int kind = 0; kind < 3; kind++)
                {
                    PageModel m = PageParser.Parse(d, p);
                    List<TextLine> pick = Pick(m, 1, i * 7 + kind);
                    if (pick.Count == 0) break;
                    PageEditor e = new PageEditor(m, Library, fonts);
                    if (kind == 0) e.ChangeLine(pick[0], new LineChange { Text = "Đã sửa trang " + (i + 1), Color = 0xCC0000 });
                    if (kind == 1) e.DeleteLine(pick[0]);
                    if (kind == 2) e.AddText(new PointD(p.Box.X0 + 20, p.Box.Y0 + 20), 15, "Chữ thêm mới " + (i + 1), sans, 14, 0x0000CC, -1, 1.2);
                    e.Apply();
                }
                expected.Add(Lines(d, p));
            }
            if (save != null)
            {
                using (FileStream o = File.Create(save)) PdfWriter.Save(d, o);
                PdfDocument again = Checks.Load(save);
                if (again.Pages.Count != d.Pages.Count || again.WasRepaired)
                {
                    bad++;
                    Console.WriteLine("saved file: {0} pages instead of {1}, repaired {2}", again.Pages.Count, d.Pages.Count, again.WasRepaired);
                }
                for (int i = 0; i < expected.Count; i++)
                {
                    string now = Lines(again, again.Pages[i]);
                    if (now == expected[i]) continue;
                    bad++;
                    string[] a = expected[i].Split('\n'), b = now.Split('\n');
                    int k = 0;
                    while (k < a.Length && k < b.Length && a[k] == b[k]) k++;
                    Console.WriteLine("saved file: page {0} reads differently, line {1}: {2} | {3}", i + 1, k, k < a.Length ? Codes(a[k]) : "-", k < b.Length ? Codes(b[k]) : "-");
                }
            }
            Console.WriteLine("{0}: {1} edits, {2} problems", Path.GetFileName(file), edits, bad);
            return bad == 0 ? 0 : 1;
        }

        /// <summary>The edge a line was aligned to must not move, whatever the new text.</summary>
        private static string Edges(TextLine old, TextLine now, string text, Edge keep)
        {
            double a, b, c, d;
            if (now.Text.Trim() != text.Trim() || Turn(old.Angle - now.Angle) > 0.01 || !old.Ink(out a, out b) || !now.Ink(out c, out d) || b <= a) return null;
            double s = (now.Origin - old.Origin).Dot(old.U), tol = 0.02 + 0.01 * old.Size;
            c += s;
            d += s;
            bool left = Math.Abs(c - a) < tol, right = Math.Abs(d - b) < tol, middle = Math.Abs(a + b - c - d) < 2 * tol;
            if (keep == Edge.Start && old.Text.Length - old.Text.TrimStart().Length != text.Length - text.TrimStart().Length) return null;
            int gaps = text.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length - 1;
            // Justified text may run over when it became far too long, and may stay short when the gaps would become too wide.
            bool ok = keep == Edge.Start ? left : keep == Edge.End ? right : keep == Edge.Center ? middle : left && (right || d > b || b - d > 0.4 * old.Em * gaps);
            return ok ? null : string.Format("aligned {0} but went from {1:0.00}..{2:0.00} to {3:0.00}..{4:0.00}", keep, a, b, c, d);
        }

        /// <summary>The first letter of a line that a crop hides, although it is on the page.</summary>
        private static string CutOff(TextLine l, RectD page)
        {
            foreach (LineGlyph g in l.Glyphs)
                foreach (double up in new[] { 0.1, 0.5 })
                {
                    PointD p = l.At((g.S0 + g.S1) / 2, up * l.Size);
                    string c = g.Op.Glyphs[g.Index].Char.Text;
                    if (!string.IsNullOrWhiteSpace(c) && page.Contains(p) && !g.Op.State.Clip.Inflate(0.8).Contains(p)) return "'" + c + "' at " + p + " is cut off in " + g.Op.Container.Path;
                }
            return null;
        }

        private static string Codes(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
                if (c >= 32 && c < 0x2000) sb.Append(c);
                else sb.AppendFormat("<{0:X4}>", (int)c);
            return sb.ToString();
        }

        private static double Turn(double a)
        {
            a = Math.Abs(a) % 360;
            return Math.Min(a, 360 - a);
        }

        private static string Squash(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
                if (c != ' ') sb.Append(c);
            return sb.ToString();
        }

        private static string Lines(PdfDocument d, PdfPage p) { return Lines(PageParser.Parse(d, p)); }

        /// <summary>Places and words of all lines, in a form that can be compared with that of another copy of the file.</summary>
        public static string Lines(PageModel m)
        {
            StringBuilder sb = new StringBuilder();
            foreach (TextLine l in m.Lines)
            {
                sb.Append(l.Origin).Append(' ');
                foreach (char c in l.Text) sb.Append(PdfFont.IsPlaceholder(c) ? '?' : c);
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
