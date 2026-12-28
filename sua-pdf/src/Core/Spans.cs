using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>
    /// A marked part of the content that states what its text means (/ActualText). Browsers write one wherever the font alone
    /// would not tell, for instance around a letter whose accent is a glyph of its own.
    /// </summary>
    internal sealed class Span
    {
        public Container Container;

        /// <summary>Bytes of the operator that begins it.</summary>
        public int Start, End;
        public string Text;

        /// <summary>The span around this one.</summary>
        public Span Outer;

        /// <summary>Another span is inside, so the text is not that of its own operators alone.</summary>
        public bool HasInner;
    }

    /// <summary>Gives glyphs of unknown meaning the text that the spans around them state.</summary>
    internal static class Spans
    {
        public static void Read(PageModel m)
        {
            Dictionary<Span, List<TextOp>> inside = new Dictionary<Span, List<TextOp>>();
            List<Span> all = new List<Span>();
            foreach (TextOp t in m.Texts)
            {
                if (t.Span == null || t.Span.HasInner || t.Span.Text.Length == 0) continue;
                List<TextOp> ops;
                if (!inside.TryGetValue(t.Span, out ops))
                {
                    inside[t.Span] = ops = new List<TextOp>();
                    all.Add(t.Span);
                }
                ops.Add(t);
            }
            foreach (Span s in all) Spread(m, inside[s], s.Text);
        }

        /// <summary>What the known glyphs do not account for is the text of the unknown ones: "ố" less an "o" leaves the two accents.</summary>
        private static void Spread(PageModel m, List<TextOp> ops, string text)
        {
            int unknown = 0, spaces = 0;
            List<string> rest = new List<string>();
            foreach (string c in LineLayout.Characters(Unicode.Decompose(text)))
            {
                if (char.IsWhiteSpace(c[0])) spaces++;
                else if (!char.IsControl(c[0])) rest.Add(c);
            }
            foreach (TextOp t in ops)
                foreach (Glyph g in t.Glyphs)
                {
                    if (!g.Char.Known) unknown++;
                    else
                        foreach (string c in LineLayout.Characters(Unicode.Decompose(g.Char.Text)))
                        {
                            if (c == " ") spaces--;
                            else if (!rest.Remove(c)) return;
                        }
                }
            // The space behind a list number is often a glyph of its own, as wide as a digit.
            foreach (TextOp t in ops)
                for (int i = 0; i < t.Glyphs.Length && spaces > 0; i++)
                {
                    if (t.Glyphs[i].Char.Known || !t.State.Font.IsBlank(t.Glyphs[i].Char)) continue;
                    t.Glyphs[i].Char = m.FontOf(t).Tell(t.Glyphs[i].Char, " ");
                    spaces--;
                    unknown--;
                }
            // A long text with one letter more or less than there are glyphs would shift all the letters behind it.
            if (unknown == 0 || rest.Count < unknown || (unknown > 3 && rest.Count > unknown)) return;

            int next = 0;
            foreach (TextOp t in ops)
                for (int i = 0; i < t.Glyphs.Length; i++)
                {
                    if (t.Glyphs[i].Char.Known) continue;
                    int n = --unknown > 0 ? 1 : rest.Count - next;
                    string said = PdfFont.Meaning(string.Concat(rest.GetRange(next, n).ToArray()));
                    next += n;
                    if (said != null) t.Glyphs[i].Char = m.FontOf(t).Tell(t.Glyphs[i].Char, said);
                }
        }
    }
}
