using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SuaPdf.Core;

namespace SuaPdf.Tests
{
    /// <summary>
    /// Puts letters that the page does not have yet at the end of every line. The file has no glyphs for them; when the font
    /// is installed they have to come out in that very font, without any note about another one.
    /// </summary>
    internal static class FontChecks
    {
        private const string Pool = "ẵẳẫỡỗỹỷỵẮẰẶẢẸẼỀỂỄỊỌỒỔỖỘỢỤỨỪỬỮỰỲÖßñçźžŵ";

        public static int Run(string file, int page, string saveTo)
        {
            PdfDocument d = Checks.Load(file);
            PdfPage p = d.Pages[page];
            EmbeddedFonts fonts = new EmbeddedFonts(d);
            PageModel first = PageParser.Parse(d, p);
            HashSet<char> there = new HashSet<char>();
            HashSet<TextLine> done = new HashSet<TextLine>();
            foreach (TextLine l in first.Lines) there.UnionWith(l.Text);

            PageEditor all = new PageEditor(first, EditChecks.Library, fonts);
            int bad = 0;
            for (int i = 0; i < first.Lines.Count; i++)
            {
                // A line that is drawn twice to look bold is changed as one.
                TextLine old = first.Lines[i];
                if (old.Hidden || old.Text.Trim().Length < 2 || old.Twins.Exists(done.Contains)) continue;
                done.Add(old);
                bad += Change(d, p, fonts, i, there, all, old);
            }
            all.Apply();
            List<string> before = Texts(PageParser.Parse(d, p));
            MemoryStream s = new MemoryStream();
            PdfWriter.Save(d, s);
            if (saveTo != null) File.WriteAllBytes(saveTo, s.ToArray());
            PdfDocument saved = PdfDocument.Load(s.ToArray(), Environment.GetEnvironmentVariable("PASSWORD"));
            List<string> after = Texts(PageParser.Parse(saved, saved.Pages[page]));
            for (int i = 0; i < Math.Max(before.Count, after.Count); i++)
                if (i >= before.Count || i >= after.Count || Known(before[i]) != Known(after[i]))
                {
                    bad++;
                    Console.WriteLine("WRONG  the saved file has " + (i < after.Count ? Say(after[i]) : "nothing") + " for " + (i < before.Count ? Say(before[i]) : "nothing"));
                }
            Console.WriteLine("{0}: {1} lines, {2} problems", Path.GetFileName(file), done.Count, bad);
            return bad == 0 ? 0 : 1;
        }

        /// <summary>Letters that a terminal does not show can be told apart by their numbers.</summary>
        private static string Say(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s) b.Append(c < 32 || (c > 126 && c < 161) || c == 0xAD || (c >= 0x2000 && c < 0x2010) || (c >= 0xD800 && c < 0xF900) || c >= 0xFFF0 ? "{" + ((int)c).ToString("X4") + "}" : c.ToString());
            return b.ToString();
        }

        /// <summary>A glyph that says nothing about its meaning gets a number, in the order in which they are met.</summary>
        private static bool Unknown(char c) { return c >= 0xE000 && c < 0xF900; }

        private static string Known(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s) b.Append(Unknown(c) ? '\uE000' : c);
            return b.ToString();
        }

        private static List<string> Texts(PageModel m)
        {
            return m.Lines.ConvertAll(delegate(TextLine l) { return l.Text; });
        }

        private static string Key(PdfFont f)
        {
            return FontLibrary.BaseKey(f.Name) + (f.Bold ? " bold" : "") + (f.Italic ? " italic" : "");
        }

        /// <summary>Changes one line, looks at the outcome and takes the change back.</summary>
        private static int Change(PdfDocument d, PdfPage p, EmbeddedFonts fonts, int index, HashSet<char> there, PageEditor all, TextLine old)
        {
            PageModel m = PageParser.Parse(d, p);
            TextLine l = m.Lines[index];
            // In place of other letters, so that a cell of a table does not grow into the next one.
            string start = l.Text.TrimEnd();
            int count = Math.Min(6, start.Length / 2), from = l.Clusters.Count, letters = 0;
            while (from > 0 && letters <= count) letters += l.Clusters[--from].Text.Trim().Length;
            // The new letters belong to the ones they stand for or to the one before.
            List<PdfFont> near = new List<PdfFont>();
            HashSet<string> had = new HashSet<string>(), close = new HashSet<string>();
            for (int i = from; i < l.Clusters.Count; i++)
                for (int k = 0; k < l.Clusters[i].Count; k++)
                {
                    PdfFont f = l.Glyphs[l.Clusters[i].First + k].Op.State.Font;
                    if (close.Add(Key(f))) near.Add(f);
                }
            foreach (LineGlyph g in l.Glyphs) had.Add(Key(g.Op.State.Font));
            bool installed = true;
            List<FontFace> faces = new List<FontFace>();
            foreach (PdfFont f in near)
            {
                FontFace same = EditChecks.Library.FindSame(f);
                if (same != null) faces.Add(same);
                installed &= same != null && FontLibrary.IsCalled(same, f);
            }
            StringBuilder fresh = new StringBuilder();
            foreach (char c in Pool)
                if (fresh.Length < count && !there.Contains(c) && faces.TrueForAll(x => x.Has(c.ToString()))) fresh.Append(c);
            int keep = start.Length - fresh.Length;
            if (keep > 0 && char.IsHighSurrogate(start[keep - 1])) keep--;
            string now = start.Substring(0, keep) + fresh;

            all.ChangeLine(old, new LineChange { Text = now });
            PageEditor e = new PageEditor(m, EditChecks.Library, fonts);
            e.ChangeLine(l, new LineChange { Text = now });
            EditResult r = e.Apply();
            TextLine n = r.FindLine(PageParser.Parse(d, p));
            // A cell that grew over its border is read together with the next one.
            int at = n == null ? -1 : n.Text.IndexOf(now, StringComparison.Ordinal), pos = 0;
            string wrong = n == null ? "the new line is not there" : at < 0 ? "reads '" + Say(n.Text) + "'" : null;
            HashSet<string> used = new HashSet<string>();
            if (at >= 0)
                foreach (Cluster c in n.Clusters)
                {
                    bool added = pos >= at + now.Length - fresh.Length;
                    if (pos >= at && pos < at + now.Length)
                        for (int k = 0; k < c.Count; k++)
                        {
                            LineGlyph g = n.Glyphs[c.First + k];
                            PdfFont f = g.Op.State.Font;
                            used.Add(f.Name);
                            // One without a meaning may well be a space.
                            if (!f.Shows(g.Char) && !(c.Text.Length == 1 && Unknown(c.Text[0])) && (added || !l.IsBroken(l.Clusters.FindIndex(x => x.Text == c.Text)))) wrong = wrong ?? "'" + Say(c.Text) + "' has no glyph";
                            if (installed && !(added ? close : had).Contains(Key(f))) wrong = wrong ?? "'" + c.Text + "' is in another font";
                        }
                    pos += c.Text.Length;
                }
            if (installed && r.Notes.Count > 0) wrong = wrong ?? "a note about another font";
            d.Undo(r.Changes);
            Console.WriteLine("{0}{1} [{2}] -> {3} | {4}{5}", wrong == null ? "ok  " : "WRONG  " + wrong + " ", installed ? "" : " (not installed)", string.Join(", ", close), string.Join(", ", used), Say(now),
                r.Notes.Count > 0 ? " | " + string.Join("; ", r.Notes) : "");
            return wrong == null ? 0 : 1;
        }
    }
}
