using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>What the editor knows about one character code of a font.</summary>
    public sealed class FontChar
    {
        public int Code;
        public int Len;

        /// <summary>Displayable text; a private use character when the file does not say what the glyph means.</summary>
        public string Text;

        /// <summary>Advance in text space for font size 1 (horizontal fonts).</summary>
        public double Width;

        /// <summary>Vertical writing: advance (negative is down) and origin offset for font size 1.</summary>
        public double AdvanceY, OriginX, OriginY;

        /// <summary>The font says what the glyph means.</summary>
        public bool Known;

        /// <summary>Only the page says so, so it has to be written down with the glyph.</summary>
        public bool Told;

        internal FontChar With(string text)
        {
            FontChar c = (FontChar)MemberwiseClone();
            c.Text = text;
            c.Known = c.Told = true;
            return c;
        }
    }

    /// <summary>A font resource: decodes strings, supplies metrics, and encodes new text when it can.</summary>
    public sealed class PdfFont
    {
        private const int FirstPlaceholder = 0xE000, LastPlaceholder = 0xF8FF;

        /// <summary>
        /// Whether a character only stands for a glyph of unknown meaning. Which one depends on the order in which
        /// the glyphs were met, so it says nothing outside of the document in memory.
        /// </summary>
        public static bool IsPlaceholder(char c) { return c >= FirstPlaceholder && c <= LastPlaceholder; }

        private readonly PdfDocument doc;
        public readonly PdfDict Dict;
        public readonly string Subtype;

        /// <summary>
        /// PostScript name without the subset tag. When the embedded font knows its name, that one: the printer of Windows
        /// numbers all fonts of a file ("CIDFont+F1"), which tells nobody that it is Times New Roman Bold.
        /// </summary>
        public readonly string Name;
        public readonly bool IsSubset, IsComposite, Vertical;
        public bool IsEmbedded { get; private set; }
        public double Ascent { get; private set; }
        public double Descent { get; private set; }
        public bool Bold { get; private set; }
        public bool Italic { get; private set; }
        public bool Serif { get; private set; }
        public bool Fixed { get; private set; }

        /// <summary>
        /// Em size for font size 1. Bitmap Type 3 fonts often use "size 1" with glyphs many units tall;
        /// a replacement font has to be scaled by this to look the same.
        /// </summary>
        public double EmScale { get; private set; }

        /// <summary>
        /// -1 when the letters themselves are drawn upside down and the text matrix turns them over, which a Type 3 font may do.
        /// The font does not tell: that its matrix points down only means that its letters are drawn that way too.
        /// </summary>
        public double UpSign { get { return upSign < 0 ? -1 : 1; } }

        /// <summary>Text on a page is not mirrored. Where its matrix is, the letters have to be as well.</summary>
        internal void SeeUsed(Matrix toPage, double stretch)
        {
            if (upSign == 0) upSign = Subtype == "Type3" && toPage.Det * stretch < 0 ? -1 : 1;
        }

        private readonly Dictionary<int, FontChar> chars = new Dictionary<int, FontChar>();
        private readonly CMap toUnicode;
        private readonly LegacyVietnamese legacy;
        private Dictionary<string, FontChar> reverse;
        private int nextPlaceholder = FirstPlaceholder, upSign;

        // simple fonts
        private readonly string[] names = new string[256];
        private bool hasEncoding, symbolic, zapf;
        private double[] widths;
        private int firstChar;
        private double missingWidth;
        private Dictionary<string, int> standardWidths;
        private bool standardFixed;
        private Matrix type3Matrix = Matrix.Identity;
        private PdfDict charProcs;

        // composite fonts
        private readonly CMap encoding;
        private readonly Dictionary<int, double> cidWidths = new Dictionary<int, double>();
        private readonly List<double[]> cidWidthRanges = new List<double[]>();
        private double defaultWidth = 1000, defaultOriginY = 880, defaultAdvanceY = -1000;
        private readonly Dictionary<int, double[]> verticals = new Dictionary<int, double[]>();
        private byte[] cidToGid;

        // font program
        private TrueTypeFont trueType;
        private CffFont cff;
        private Type1Font type1;

        /// <summary>What the embedded font says about its style; null when it has lost its names.</summary>
        private bool? ownBold, ownItalic;

        public PdfFont(PdfDocument doc, PdfDict dict)
        {
            this.doc = doc;
            Dict = dict;
            Subtype = doc.GetName(dict, "Subtype") ?? "Type1";
            string baseName = NameOf(doc, dict);
            IsSubset = PlainName(baseName) != baseName;
            IsComposite = Subtype == "Type0";

            PdfObj tu = doc.Get(dict, "ToUnicode");
            if (tu is PdfStream || tu is PdfName)
            {
                try
                {
                    toUnicode = CMap.FromObject(doc, tu);
                }
                catch (PdfException)
                {
                }
            }

            PdfDict descriptor;
            if (IsComposite)
            {
                PdfArray da = doc.GetArray(dict, "DescendantFonts");
                PdfDict desc = (da == null ? null : doc.Resolve(da[0]) as PdfDict) ?? new PdfDict();
                encoding = CMap.FromObject(doc, doc.Get(dict, "Encoding") ?? new PdfName("Identity-H"));
                Vertical = encoding.Vertical;
                descriptor = doc.GetDict(desc, "FontDescriptor");
                ReadCidMetrics(desc);
                PdfStream map = doc.Get(desc, "CIDToGIDMap") as PdfStream;
                if (map != null) cidToGid = doc.Decode(map);
            }
            else descriptor = doc.GetDict(dict, "FontDescriptor");

            int flags = descriptor == null ? 0 : doc.GetInt(descriptor, "Flags", 0);
            symbolic = (flags & 4) != 0 && (flags & 32) == 0;
            string own = LoadProgram(descriptor);
            Name = own == null || FontLibrary.Key(own) == FontLibrary.Key(PlainName(baseName)) ? PlainName(baseName) : own;
            legacy = LegacyVietnamese.For(Name);
            if (!IsComposite) ReadSimple(descriptor);
            ReadStyle(descriptor, flags);
            ReadHeights(descriptor);
        }

        /// <summary>The name as stored. Type 3 fonts often carry it only in their descriptor.</summary>
        public static string NameOf(PdfDocument doc, PdfDict font)
        {
            PdfDict descriptor = doc.GetDict(font, "FontDescriptor");
            return doc.GetName(font, "BaseFont") ?? (descriptor == null ? null : doc.GetName(descriptor, "FontName")) ?? doc.GetName(font, "Name") ?? "";
        }

        /// <summary>Font name without the tag that marks a subset.</summary>
        public static string PlainName(string name) { return name != null && name.Length > 7 && name[6] == '+' ? name.Substring(7) : name; }

        // ---------------------------------------------------------------- loading

        /// <summary>Reads the embedded font and returns the name it was made with, if it still has it.</summary>
        private string LoadProgram(PdfDict descriptor)
        {
            if (Subtype == "Type3")
            {
                IsEmbedded = true;
                return null;
            }
            if (descriptor == null) return null;
            PdfStream f1 = doc.Get(descriptor, "FontFile") as PdfStream, f2 = doc.Get(descriptor, "FontFile2") as PdfStream, f3 = doc.Get(descriptor, "FontFile3") as PdfStream;
            PdfStream f = f2 ?? f3 ?? f1;
            if (f == null) return null;
            IsEmbedded = true;
            string own = null;
            try
            {
                byte[] b = doc.Decode(f);
                if (b.Length < 4) return null;
                // Trust the data rather than the key: mislabelled programs are common.
                if ((b[0] == 0 && b[1] == 1 && b[2] == 0) || (b[0] == 't' && b[1] == 'r') || (b[0] == 'O' && b[1] == 'T') || (b[0] == 't' && b[1] == 't'))
                {
                    trueType = TrueTypeFont.Parse(b, 0);
                    if (trueType != null && trueType.HasOwnName)
                    {
                        own = string.IsNullOrEmpty(trueType.PostScriptName) ? trueType.FullName ?? trueType.Family : trueType.PostScriptName;
                        ownBold = trueType.IsBold;
                        ownItalic = trueType.IsItalic;
                    }
                    if (trueType != null && !trueType.HasGlyf && trueType.Cff != null)
                    {
                        cff = trueType.Cff;
                        if (!trueType.HasUnicodeMap) trueType = null;
                    }
                }
                else if (b[0] == 1 && b[1] == 0) cff = CffFont.Parse(b);
                else type1 = Type1Font.Parse(b);
            }
            catch (PdfException)
            {
            }
            return own;
        }

        private static string StandardAlias(string name)
        {
            string n = name.Replace(" ", "").Replace(",", "-");
            bool bold = n.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0;
            bool italic = n.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Oblique", StringComparison.OrdinalIgnoreCase) >= 0;
            if (n.StartsWith("Courier", StringComparison.Ordinal)) return "Courier";
            if (n.StartsWith("Helvetica", StringComparison.Ordinal) || n.StartsWith("Arial", StringComparison.Ordinal)) return bold ? "Helvetica-Bold" : "Helvetica";
            if (n.StartsWith("Times", StringComparison.Ordinal)) return bold ? (italic ? "Times-BoldItalic" : "Times-Bold") : italic ? "Times-Italic" : "Times-Roman";
            if (n.StartsWith("Symbol", StringComparison.Ordinal)) return "Symbol";
            if (n.StartsWith("ZapfDingbats", StringComparison.Ordinal)) return "ZapfDingbats";
            return null;
        }

        private void ReadSimple(PdfDict descriptor)
        {
            string std = StandardAlias(Name);
            zapf = std == "ZapfDingbats";
            string[] basis = null;
            PdfObj enc = doc.Get(Dict, "Encoding");
            PdfDict ed = enc as PdfDict;
            string baseName = enc is PdfName ? ((PdfName)enc).Value : ed == null ? null : doc.GetName(ed, "BaseEncoding");
            if (baseName == "WinAnsiEncoding") basis = FontData.Encodings["WinAnsi"];
            else if (baseName == "MacRomanEncoding") basis = FontData.Encodings["MacRoman"];
            else if (baseName == "MacExpertEncoding") basis = FontData.Encodings["MacExpert"];
            else if (baseName == "StandardEncoding") basis = FontData.Encodings["Standard"];
            hasEncoding = basis != null || ed != null;
            if (basis == null)
            {
                if (type1 != null) basis = type1.Encoding;
                else if (cff != null && !cff.IsCid) basis = cff.Encoding;
                else if (!IsEmbedded && std == "Symbol") basis = FontData.Encodings["Symbol"];
                else if (!IsEmbedded && zapf) basis = FontData.Encodings["ZapfDingbats"];
                else if (Subtype != "Type3" && !(symbolic && trueType != null)) basis = FontData.Encodings["Standard"];
            }
            if (basis != null) Array.Copy(basis, names, 256);
            PdfArray diff = ed == null ? null : doc.GetArray(ed, "Differences");
            if (diff != null)
            {
                int c = 0;
                foreach (PdfObj o in diff.Items)
                {
                    PdfObj r = doc.Resolve(o);
                    PdfNum n = r as PdfNum;
                    PdfName nm = r as PdfName;
                    if (n != null) c = n.Int;
                    else if (nm != null)
                    {
                        if (c >= 0 && c < 256) names[c] = nm.Value;
                        c++;
                    }
                }
            }

            PdfArray w = doc.GetArray(Dict, "Widths");
            missingWidth = descriptor == null ? 0 : doc.GetNum(descriptor, "MissingWidth", 0);
            if (w != null)
            {
                firstChar = doc.GetInt(Dict, "FirstChar", 0);
                widths = new double[w.Count];
                for (int i = 0; i < widths.Length; i++)
                {
                    PdfNum n = doc.Resolve(w[i]) as PdfNum;
                    widths[i] = n == null ? 0 : n.Value;
                }
            }
            else
            {
                std = std ?? "Helvetica";
                standardFixed = std == "Courier";
                if (!standardFixed) FontData.Widths.TryGetValue(std, out standardWidths);
            }
            if (Subtype == "Type3")
            {
                double[] m = doc.GetNums(Dict, "FontMatrix", 6);
                if (m != null) type3Matrix = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                else type3Matrix = new Matrix(0.001, 0, 0, 0.001, 0, 0);
                charProcs = doc.GetDict(Dict, "CharProcs");
            }
        }

        private void ReadCidMetrics(PdfDict desc)
        {
            defaultWidth = doc.GetNum(desc, "DW", 1000);
            PdfArray w = doc.GetArray(desc, "W");
            for (int i = 0; w != null && i < w.Count;)
            {
                PdfNum a = doc.Resolve(w[i]) as PdfNum;
                PdfObj b = doc.Resolve(w[i + 1]);
                PdfArray list = b as PdfArray;
                if (a == null) break;
                if (list != null)
                {
                    for (int k = 0; k < list.Count; k++)
                    {
                        PdfNum n = doc.Resolve(list[k]) as PdfNum;
                        if (n != null) cidWidths[a.Int + k] = n.Value;
                    }
                    i += 2;
                }
                else
                {
                    PdfNum e = b as PdfNum, v = doc.Resolve(w[i + 2]) as PdfNum;
                    if (e == null || v == null) break;
                    cidWidthRanges.Add(new[] { a.Value, e.Value, v.Value });
                    i += 3;
                }
            }
            if (!Vertical) return;
            double[] dw2 = doc.GetNums(desc, "DW2", 2);
            if (dw2 != null)
            {
                defaultOriginY = dw2[0];
                defaultAdvanceY = dw2[1];
            }
            PdfArray w2 = doc.GetArray(desc, "W2");
            for (int i = 0; w2 != null && i < w2.Count;)
            {
                PdfNum a = doc.Resolve(w2[i]) as PdfNum;
                PdfArray list = doc.Resolve(w2[i + 1]) as PdfArray;
                if (a == null) break;
                if (list != null)
                {
                    for (int k = 0; k + 2 < list.Count; k += 3) verticals[a.Int + k / 3] = new[] { NumAt(list, k), NumAt(list, k + 1), NumAt(list, k + 2) };
                    i += 2;
                }
                else
                {
                    int last = (int)NumAt(w2, i + 1);
                    for (int c = a.Int; c <= last && c - a.Int < 65536; c++) verticals[c] = new[] { NumAt(w2, i + 2), NumAt(w2, i + 3), NumAt(w2, i + 4) };
                    i += 5;
                }
            }
        }

        private double NumAt(PdfArray a, int i)
        {
            PdfNum n = doc.Resolve(a[i]) as PdfNum;
            return n == null ? 0 : n.Value;
        }

        private static bool Has(string s, string part) { return s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>Whether the name of a font says that its letters are bold.</summary>
        internal static bool SaysBold(string name)
        {
            return Has(name, "Bold") || Has(name, "Black") || Has(name, "Heavy") || Has(name, "Demi") || name.EndsWith("-Medi", StringComparison.Ordinal)
                || name.EndsWith("-MediItal", StringComparison.Ordinal) || name.StartsWith("CMBX", StringComparison.Ordinal);
        }

        private void ReadStyle(PdfDict descriptor, int flags)
        {
            // Bold and slanted here mean the shape of the letters. A regular font that is only drawn bold stays a regular one.
            Bold = ownBold ?? (SaysBold(Name) || (flags & (1 << 18)) != 0 || (descriptor != null && doc.GetNum(descriptor, "FontWeight", 400) >= 600)
                || (trueType != null && trueType.IsBold && !Has(Name, "Regu")));
            Italic = Has(Name, "Italic") || Has(Name, "Oblique") || Name.EndsWith("Ital", StringComparison.Ordinal) || (ownItalic ?? ((flags & 64) != 0
                || (descriptor != null && Math.Abs(doc.GetNum(descriptor, "ItalicAngle", 0)) > 1) || (trueType != null && trueType.IsItalic)));
            Fixed = (flags & 1) != 0 || Has(Name, "Courier") || Has(Name, "Mono") || Has(Name, "Consol");
            bool? serif = HasSerifName(Name);
            if (serif == null && trueType != null) serif = trueType.Serif;
            Serif = serif ?? (flags & 2) != 0;
            if (serif != null || Fixed || trueType == null) return;
            // Many files do not say. A lower case l is a plain bar in one kind of font and has feet in the other.
            FontChar[] l = Italic ? null : Encode("l");
            RectD box;
            if (l == null || !trueType.GlyphBox(IsComposite ? Gid(encoding.Cid(l[0].Code)) : SimpleGid(l[0].Code), out box) || box.Height <= 0) return;
            double k = box.Width / box.Height;
            if (k < (Bold ? 0.25 : 0.2)) Serif = false;
            else if (k > (Bold ? 0.36 : 0.28)) Serif = true;
        }

        /// <summary>
        /// Programs that recognise the text of scanned pages often write it in a font that has the same box for every
        /// letter, because nobody is meant to see it.
        /// </summary>
        /// <param name="page">The text of a page, to see which letters there are.</param>
        internal bool HasOnlyBoxes(List<TextOp> page)
        {
            const int Enough = 5;
            if (trueType == null) return false;
            HashSet<int> codes = new HashSet<int>();
            foreach (TextOp t in page)
                if (t.State.Font == this)
                    foreach (Glyph g in t.Glyphs) codes.Add(g.Char.Code);
            RectD first = RectD.Empty, box;
            int n = 0;
            foreach (int c in codes)
            {
                if (!trueType.GlyphBox(IsComposite ? Gid(encoding.Cid(c)) : SimpleGid(c), out box)) continue;
                if (n++ == 0) first = box;
                else if (box.X0 != first.X0 || box.Y0 != first.Y0 || box.X1 != first.X1 || box.Y1 != first.Y1) return false;
            }
            return n >= Enough;
        }

        /// <summary>What a typeface name says about serifs; null when it says nothing.</summary>
        internal static bool? HasSerifName(string name)
        {
            foreach (string s in SansNames)
                if (Has(name, s)) return false;
            foreach (string s in SerifNames)
                if (Has(name, s)) return true;
            return null;
        }

        private static readonly string[] SerifNames = { "Times", "VnTime", "Serif", "Roman", "Georgia", "Cambria", "Garamond", "NimbusRom", "Termes", "Minion",
            "Palatino", "Pagella", "Bookman", "Schoolbook", "Baskerville", "Caslon", "Bodoni", "Didot", "Charter", "CMR", "CMBX", "CMTI", "CMCSC", "SFRM", "SimSun", "Mincho", "Song", "Constantia" };
        private static readonly string[] SansNames = { "Sans", "Arial", "Helvetica", "Gothic", "Grotesk", "Myriad", "Futura", "Univers", "Verdana", "Tahoma", "Calibri", "Segoe",
            "Aptos", "Trebuchet", "Roboto", "Inter", "Lato", "Montserrat", "Poppins", "YaHei", "SimHei", "HeiTi", "Consolas", "LucidaConsole", "Lucida Console", "VnArial", "CMSS" };

        private void ReadHeights(PdfDict descriptor)
        {
            double a = 0, d = 0;
            EmScale = 1;
            if (Subtype == "Type3")
            {
                double[] b = doc.GetNums(Dict, "FontBBox", 4);
                double k = Math.Abs(type3Matrix.D), top = b == null ? 0 : Math.Max(b[1], b[3]) * k, bottom = b == null ? 0 : Math.Min(b[1], b[3]) * k;
                double em = (top - bottom) / 1.2;
                if (em < 1e-6)
                {
                    // An empty box is legal; judge by the widths instead (about half an em on average).
                    double sum = 0;
                    int n = 0;
                    foreach (double w in widths ?? new double[0])
                        if (w != 0)
                        {
                            sum += Math.Abs(w * type3Matrix.A);
                            n++;
                        }
                    em = n == 0 ? 1 : sum / n / 0.5;
                    top = em * 0.8;
                    bottom = -em * 0.21;
                }
                if (em < 0.4 || em > 1.8) EmScale = em;
                Ascent = Math.Min(top, 1.2 * EmScale);
                Descent = Math.Max(Math.Min(bottom, 0), -0.4 * EmScale);
                return;
            }
            if (descriptor != null)
            {
                a = doc.GetNum(descriptor, "Ascent", 0);
                d = doc.GetNum(descriptor, "Descent", 0);
            }
            if (d > 0) d = -d;
            if ((a < 400 || a > 1500) && trueType != null && trueType.Ascender > 0)
            {
                a = trueType.Ascender * 1000.0 / trueType.UnitsPerEm;
                d = trueType.Descender * 1000.0 / trueType.UnitsPerEm;
            }
            if (a < 400 || a > 1500) a = 800;
            if (d < -600 || d > -50) d = -210;
            Ascent = Math.Min(a, 1000) / 1000;
            Descent = Math.Max(d, -350) / 1000;
        }

        // ---------------------------------------------------------------- decoding

        public FontChar NextChar(byte[] s, ref int p)
        {
            int len = 1, code;
            if (IsComposite) code = encoding.Next(s, ref p, out len);
            else code = s[p++];
            return Char(code, len);
        }

        private FontChar Char(int code, int len)
        {
            FontChar c;
            if (chars.TryGetValue(code, out c)) return c;
            c = new FontChar { Code = code, Len = len };
            string t = Meaning(TextOf(code));
            c.Known = t != null;
            c.Text = t ?? Placeholder();
            if (IsComposite)
            {
                int cid = encoding.Cid(code);
                double w = CidWidth(cid, code);
                c.Width = w / 1000;
                if (Vertical)
                {
                    double[] v;
                    if (!verticals.TryGetValue(cid, out v)) v = new[] { defaultAdvanceY, w / 2, defaultOriginY };
                    c.AdvanceY = v[0] / 1000;
                    c.OriginX = v[1] / 1000;
                    c.OriginY = v[2] / 1000;
                }
            }
            else c.Width = SimpleWidth(code) * (Subtype == "Type3" ? type3Matrix.A : 0.001);
            chars[code] = c;
            return c;
        }

        private string Placeholder()
        {
            if (nextPlaceholder > LastPlaceholder) nextPlaceholder = FirstPlaceholder;
            return ((char)nextPlaceholder++).ToString();
        }

        /// <summary>Folds presentation forms people do not type; null for text that carries no meaning.</summary>
        internal static string Meaning(string t)
        {
            if (string.IsNullOrEmpty(t)) return null;
            if (t.Length == 1)
            {
                char c = t[0];
                if (c == '\u00A0' || c == '\t' || c == '\r' || c == '\n') return " ";
                if (c == '\u00AD' || c == '\u2010' || c == '\u2011') return "-";
                // Codes of Windows-1252 taken for Unicode.
                if (c >= 0x80 && c < 0xA0) return FontData.NameToUnicode(FontData.Encodings["WinAnsi"][c], false);
                if (!Unicode.IsSound(t) || IsPlaceholder(c)) return null;
                if (c >= '\uFB00' && c <= '\uFB06') return t.Normalize(NormalizationForm.FormKC);
                return t;
            }
            t = Unicode.IsSound(t) ? LineLayout.Clean(t) : "";
            return t.Length == 0 ? null : t;
        }

        private string TextOf(int code)
        {
            string t = PlainTextOf(code);
            return t == null || legacy == null ? t : legacy.Decode(t);
        }

        private string PlainTextOf(int code)
        {
            string t = toUnicode == null ? null : toUnicode.TextOf(code);
            if (!string.IsNullOrEmpty(t) && t != "\0" && t != "\uFFFD") return t;
            if (IsComposite)
            {
                t = encoding.TextOf(code);
                if (t != null) return t;
                int cid = encoding.Cid(code);
                if (trueType != null) return trueType.TextFromGid(Gid(cid));
                if (cff != null && !cff.IsCid && cid < cff.Names.Count) return FontData.NameToUnicode(cff.Names[cid], false);
                return null;
            }
            if (names[code] != null)
            {
                t = FontData.NameToUnicode(names[code], zapf);
                if (t != null) return t;
            }
            if (trueType != null)
            {
                t = trueType.TextFromGid(SimpleGid(code));
                if (t != null) return t;
                // Symbolic subsets often keep the original WinAnsi codes.
                if (names[code] == null && !hasEncoding) return FontData.NameToUnicode(FontData.Encodings["WinAnsi"][code], false);
            }
            return null;
        }

        private double SimpleWidth(int code)
        {
            if (widths != null)
            {
                int i = code - firstChar;
                return i >= 0 && i < widths.Length ? widths[i] : missingWidth;
            }
            if (standardFixed) return 600;
            int w;
            string n = names[code];
            if (n != null && standardWidths != null && standardWidths.TryGetValue(n, out w)) return w;
            return missingWidth;
        }

        private double CidWidth(int cid, int code)
        {
            double w;
            if (encoding.CidsUnknown)
            {
                if (code < 32 || code > 255) return defaultWidth;
                // The Adobe CJK collections start with the ASCII letters at CID 1.
                return code < 127 && cidWidths.TryGetValue(code - 31, out w) ? w : defaultWidth / 2;
            }
            if (cidWidths.TryGetValue(cid, out w)) return w;
            foreach (double[] r in cidWidthRanges)
                if (cid >= r[0] && cid <= r[1]) return r[2];
            return defaultWidth;
        }

        private int Gid(int cid)
        {
            if (cidToGid == null) return cid;
            return cid * 2 + 1 < cidToGid.Length ? (cidToGid[cid * 2] << 8) | cidToGid[cid * 2 + 1] : 0;
        }

        private int SimpleGid(int code)
        {
            int g = 0;
            string n = names[code];
            if (hasEncoding && n != null)
            {
                string u = FontData.NameToUnicode(n, false);
                if (u != null && u.Length == 1) g = trueType.GidFromUnicode(u[0]);
                if (g == 0) g = trueType.GidFromMac(Array.IndexOf(FontData.Encodings["MacRoman"], n));
                if (g == 0) g = trueType.GidFromName(n);
            }
            if (g == 0) g = trueType.GidFromSymbol(code);
            if (g == 0) g = trueType.GidFromMac(code);
            if (g == 0 && !hasEncoding) g = trueType.GidFromUnicode(code);
            return g;
        }

        // ---------------------------------------------------------------- encoding

        /// <summary>
        /// Finds the codes that show <paramref name="text"/> (one user character) with this very font,
        /// or null. Subset fonts only hold the glyphs the author used, so the glyph itself is checked.
        /// </summary>
        public FontChar[] Encode(string text)
        {
            if (reverse == null) BuildReverse();
            if (legacy == null || !legacy.UsesMarks)
            {
                FontChar one = EncodeOne(text);
                return one == null ? null : new[] { one };
            }
            string raw = legacy.Encode(text);
            if (raw == null) return null;
            FontChar[] r = new FontChar[raw.Length];
            for (int i = 0; i < r.Length; i++)
                if (!reverse.TryGetValue(raw.Substring(i, 1), out r[i])) return null;
            return r;
        }

        private FontChar EncodeOne(string text)
        {
            FontChar c;
            if (reverse.TryGetValue(text, out c)) return c;
            // Characters already on the page always work, including ones without a known meaning.
            foreach (FontChar k in chars.Values)
                if (k.Text == text && Shows(k)) return k;
            if (IsComposite && encoding.CidsUnknown && !IsEmbedded)
            {
                int code = encoding.CodeForText(text);
                if (code >= 0) return Char(code, encoding.LengthOf(code));
            }
            return null;
        }

        private void BuildReverse()
        {
            reverse = new Dictionary<string, FontChar>(StringComparer.Ordinal);
            List<int> codes = new List<int>();
            if (!IsComposite)
                for (int i = 0; i < 256; i++) codes.Add(i);
            else
            {
                if (toUnicode != null) codes.AddRange(toUnicode.CodesWithText());
                else if (trueType != null && cidToGid == null)
                    for (int g = 1; g < trueType.NumGlyphs; g++) codes.Add(g);
                else if (cff != null && !cff.IsCid)
                    for (int g = 1; g < cff.Names.Count; g++) codes.Add(g);
                codes.Sort();
            }
            // Codes that stand for a character directly come first; a tab is only a poor substitute for a space.
            for (int pass = 0; pass < 2; pass++)
                foreach (int code in codes)
                {
                    // Fonts with separate marks have upper and lower case marks that decode to the same text.
                    string raw = legacy != null && legacy.UsesMarks ? PlainTextOf(code) : TextOf(code), t = Meaning(raw);
                    if (t == null || (raw == t) != (pass == 0) || reverse.ContainsKey(t) || !HasGlyph(code, t)) continue;
                    reverse[t] = Char(code, IsComposite ? encoding.LengthOf(code) : 1);
                }
        }

        /// <summary>
        /// False when the embedded font has no drawing for a character that is on the page: it shows as
        /// nothing or as a box. Typical for files edited by programs that do not check the font.
        /// </summary>
        public bool Shows(FontChar c) { return !IsEmbedded || c.Text.Trim().Length == 0 || HasOutline(c.Code, c.Text); }

        /// <summary>Whether the embedded font certainly draws nothing for the glyph.</summary>
        internal bool IsBlank(FontChar c)
        {
            if (Subtype != "Type3") return IsEmbedded && !HasOutline(c.Code, c.Text);
            PdfStream proc = charProcs == null || names[c.Code] == null ? null : doc.Get(charProcs, names[c.Code]) as PdfStream;
            if (proc == null) return false;
            try
            {
                // Only the width is set: "600 0 d0".
                byte[] b = doc.Decode(proc);
                string s = PdfLexer.Latin1(b, 0, b.Length).TrimEnd();
                return s.EndsWith(" d0", StringComparison.Ordinal) || s.EndsWith(" d1", StringComparison.Ordinal);
            }
            catch (PdfException)
            {
                return false;
            }
        }

        /// <summary>Width of a character in em; NaN when the font does not have it.</summary>
        public double WidthOf(char ch)
        {
            FontChar[] c = Encode(ch.ToString());
            if (c == null) return double.NaN;
            double w = 0;
            foreach (FontChar k in c) w += k.Width;
            return w / EmScale;
        }

        private bool HasGlyph(int code, string text) { return (IsComposite || Subtype == "Type3" || !IsEmbedded || Listed(code)) && HasOutline(code, text); }

        private bool HasOutline(int code, string text)
        {
            bool blank = text == " ";
            if (Subtype == "Type3") return names[code] != null && charProcs != null && charProcs.Has(names[code]);
            if (!IsEmbedded)
            {
                if (IsComposite) return toUnicode != null;
                return names[code] != null && (widths == null ? SimpleWidth(code) > 0 : Listed(code));
            }
            if (IsComposite)
            {
                int cid = encoding.Cid(code);
                if (cff != null)
                {
                    int g = cid;
                    if (cff.IsCid && !cff.ByCid.TryGetValue(cid, out g)) return false;
                    return blank ? g < cff.Count : cff.HasOutline(g);
                }
                if (trueType != null)
                {
                    int g = Gid(cid);
                    return g > 0 && g < trueType.NumGlyphs && (blank ? CidWidth(cid, code) > 0 : trueType.HasOutline(g));
                }
                return false;
            }
            if (type1 != null) return names[code] != null && type1.Glyphs.Contains(names[code]);
            if (cff != null)
            {
                if (cff.IsCid) return code < cff.Count && cff.HasOutline(code);
                int g;
                return names[code] != null && cff.ByName.TryGetValue(names[code], out g) && (blank || cff.HasOutline(g));
            }
            if (trueType != null)
            {
                int g = SimpleGid(code);
                return blank ? g > 0 || SimpleWidth(code) > 0 : g > 0 && trueType.HasOutline(g);
            }
            // The program could not be read: accept only codes the page already uses.
            return chars.ContainsKey(code);
        }

        private bool Listed(int code)
        {
            if (widths == null) return true;
            int i = code - firstChar;
            return i >= 0 && i < widths.Length && widths[i] != 0;
        }
    }
}
