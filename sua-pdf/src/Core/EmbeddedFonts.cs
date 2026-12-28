using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>A system font added to the document, holding only the glyphs that edits have used.</summary>
    public sealed class EmbeddedFont
    {
        public readonly FontFace Face;
        internal readonly SortedDictionary<int, string> Used = new SortedDictionary<int, string>();
        internal int TypeZero, Descendant, Descriptor, Program, ToUnicode;

        /// <summary>Program object and glyph count last written; undo can bring back an older, smaller one.</summary>
        internal PdfObj WrittenProgram;
        internal int WrittenCount;

        internal EmbeddedFont(FontFace face) { Face = face; }

        public PdfRef Ref { get { return new PdfRef(TypeZero, 0); } }

        /// <summary>Glyph for one user character; 0 when the font lacks it.</summary>
        public int Glyph(string ch)
        {
            int cp = ch.Length > 1 && char.IsSurrogatePair(ch, 0) ? char.ConvertToUtf32(ch, 0) : ch[0];
            return Face.Font.GidFromUnicode(cp);
        }

        /// <summary>Advance for font size 1.</summary>
        public double Width(int gid) { return Face.Font.Advance(gid) / 1000; }
    }

    /// <summary>Keeps one embedded copy per system font and writes its objects into the document.</summary>
    public sealed class EmbeddedFonts
    {
        private readonly PdfDocument doc;
        private readonly Dictionary<string, EmbeddedFont> fonts = new Dictionary<string, EmbeddedFont>(StringComparer.OrdinalIgnoreCase);

        public EmbeddedFonts(PdfDocument doc) { this.doc = doc; }

        public EmbeddedFont Get(FontFace face)
        {
            EmbeddedFont f;
            string key = face.Path + "|" + face.Index;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new EmbeddedFont(face);
            return f;
        }

        public void Use(EmbeddedFont f, int gid, string text)
        {
            if (!f.Used.ContainsKey(gid)) f.Used[gid] = text;
        }

        /// <summary>Hands out the object numbers, so that content can refer to the font before it is written.</summary>
        public void Reserve(EmbeddedFont f)
        {
            if (f.TypeZero != 0) return;
            f.TypeZero = doc.NewNum();
            f.Descendant = doc.NewNum();
            f.Descriptor = doc.NewNum();
            f.Program = doc.NewNum();
            f.ToUnicode = doc.NewNum();
        }

        /// <summary>Writes (or refreshes) the font objects so that every used glyph is present.</summary>
        public void Write(EmbeddedFont f)
        {
            Reserve(f);
            if (f.WrittenProgram != null && f.WrittenCount == f.Used.Count && ReferenceEquals(doc.GetObj(f.Program), f.WrittenProgram)) return;

            TrueTypeFont t = f.Face.Font;
            byte[] data = t.Subset(f.Used.Keys);
            string name = Tag(f) + "+" + PsName(f.Face);
            double k = 1000.0 / t.UnitsPerEm;

            PdfDict pd = new PdfDict().With("Length1", new PdfNum(data.Length));
            f.WrittenProgram = new PdfStream(pd, data);
            f.WrittenCount = f.Used.Count;
            doc.Set(f.Program, f.WrittenProgram);

            int flags = 4 | (f.Face.Fixed ? 1 : 0) | (f.Face.Serif ? 2 : 0) | (f.Face.Italic ? 64 : 0) | (f.Face.Bold ? 1 << 18 : 0);
            int[] b = t.BBox ?? new[] { 0, t.Descender, t.UnitsPerEm, t.Ascender };
            doc.Set(f.Descriptor, new PdfDict()
                .With("Type", new PdfName("FontDescriptor"))
                .With("FontName", new PdfName(name))
                .With("Flags", new PdfNum(flags))
                .With("FontBBox", PdfArray.Of(Math.Round(b[0] * k), Math.Round(b[1] * k), Math.Round(b[2] * k), Math.Round(b[3] * k)))
                .With("ItalicAngle", new PdfNum(t.ItalicAngle))
                .With("Ascent", new PdfNum(Math.Round(t.Ascender * k)))
                .With("Descent", new PdfNum(Math.Round(t.Descender * k)))
                .With("CapHeight", new PdfNum(Math.Round((t.CapHeight > 0 ? t.CapHeight : t.Ascender * 0.75) * k)))
                .With("StemV", new PdfNum(f.Face.Bold ? 140 : 80))
                .With("FontFile2", new PdfRef(f.Program, 0)));

            PdfArray w = new PdfArray();
            foreach (int g in f.Used.Keys)
            {
                w.Items.Add(new PdfNum(g));
                w.Items.Add(new PdfArray(new PdfObj[] { new PdfNum(Math.Round(t.Advance(g), 2)) }));
            }
            doc.Set(f.Descendant, new PdfDict()
                .With("Type", new PdfName("Font"))
                .With("Subtype", new PdfName("CIDFontType2"))
                .With("BaseFont", new PdfName(name))
                .With("CIDSystemInfo", new PdfDict().With("Registry", new PdfStr(PdfLexer.Latin1("Adobe"), false)).With("Ordering", new PdfStr(PdfLexer.Latin1("Identity"), false)).With("Supplement", new PdfNum(0)))
                .With("FontDescriptor", new PdfRef(f.Descriptor, 0))
                .With("CIDToGIDMap", new PdfName("Identity"))
                .With("DW", new PdfNum(1000))
                .With("W", w));

            doc.Set(f.ToUnicode, new PdfStream(new PdfDict(), UnicodeMap(f)));

            // A fresh dictionary object every time: parsed fonts are cached by it.
            doc.Set(f.TypeZero, new PdfDict()
                .With("Type", new PdfName("Font"))
                .With("Subtype", new PdfName("Type0"))
                .With("BaseFont", new PdfName(name))
                .With("Encoding", new PdfName("Identity-H"))
                .With("DescendantFonts", new PdfArray(new PdfObj[] { new PdfRef(f.Descendant, 0) }))
                .With("ToUnicode", new PdfRef(f.ToUnicode, 0)));
        }

        private static string PsName(FontFace f)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in f.PostScriptName ?? f.FullName ?? f.Family)
                if (c > 32 && c < 127 && PdfLexer.IsRegular((byte)c) && c != '#') sb.Append(c);
            return sb.Length == 0 ? "Font" : sb.ToString();
        }

        /// <summary>Six letters derived from the glyph set, as subset fonts require.</summary>
        private static string Tag(EmbeddedFont f)
        {
            uint h = 2166136261;
            foreach (int g in f.Used.Keys) h = unchecked((h ^ (uint)g) * 16777619);
            char[] c = new char[6];
            for (int i = 0; i < 6; i++)
            {
                c[i] = (char)('A' + h % 26);
                h = unchecked(h / 26 + (h << 7) + 11);
            }
            return new string(c);
        }

        private static byte[] UnicodeMap(EmbeddedFont f)
        {
            ByteWriter w = new ByteWriter();
            w.Raw("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo <</Registry (Adobe) /Ordering (UCS) /Supplement 0>> def\n");
            w.Raw("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            List<KeyValuePair<int, string>> all = new List<KeyValuePair<int, string>>(f.Used);
            for (int i = 0; i < all.Count; i += 100)
            {
                int n = Math.Min(100, all.Count - i);
                w.Int(n).Raw(" beginbfchar\n");
                for (int k = i; k < i + n; k++)
                {
                    w.Raw("<" + all[k].Key.ToString("X4") + "> <");
                    foreach (char c in all[k].Value) w.Raw(((int)c).ToString("X4"));
                    w.Raw(">\n");
                }
                w.Raw("endbfchar\n");
            }
            w.Raw("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            return w.ToArray();
        }
    }
}
