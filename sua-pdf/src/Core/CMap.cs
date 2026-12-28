using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>Character code map: code to CID (encodings) or code to text (ToUnicode).</summary>
    public sealed class CMap
    {
        /// <summary>Ranges shorter than this are expanded so that lookups stay constant time.</summary>
        private const int SmallRange = 512;

        private struct Space
        {
            public int Len;
            public uint Lo, Hi;
        }

        private struct Range
        {
            public int Lo, Hi, Cid;
            public string Text;
        }

        private readonly List<Space> spaces = new List<Space>();
        private readonly Dictionary<int, int> cids = new Dictionary<int, int>();
        private readonly List<Range> cidRanges = new List<Range>();
        private readonly Dictionary<int, string> texts = new Dictionary<int, string>();
        private readonly List<Range> textRanges = new List<Range>();
        private Encoding codePage;
        private bool identity, unicodeCodes;

        public bool Vertical { get; private set; }

        /// <summary>Set for predefined CJK maps whose CIDs are not known here; widths then use the default.</summary>
        public bool CidsUnknown { get; private set; }

        public static CMap FromObject(PdfDocument doc, PdfObj o)
        {
            CMap m = new CMap();
            PdfName n = o as PdfName;
            if (n != null) m.UseNamed(n.Value);
            PdfStream s = o as PdfStream;
            if (s != null)
            {
                PdfObj use = doc.Resolve(s.Dict["UseCMap"]);
                PdfName un = use as PdfName;
                if (un != null) m.UseNamed(un.Value);
                else if (use is PdfStream) m.Parse(doc.Decode((PdfStream)use));
                m.Parse(doc.Decode(s));
                m.FixByteOrder();
                if (doc.GetInt(s.Dict, "WMode", 0) == 1) m.Vertical = true;
            }
            return m;
        }

        private void UseNamed(string name)
        {
            Vertical = name.EndsWith("-V", StringComparison.Ordinal) || name == "V";
            if (name == "Identity-H" || name == "Identity-V")
            {
                identity = true;
                return;
            }
            CidsUnknown = true;
            if (name.Contains("-UCS2-") || name.Contains("-UTF16-"))
            {
                unicodeCodes = true;
                return;
            }
            int page = name.StartsWith("GB", StringComparison.Ordinal) ? 936
                : name.Contains("B5") || name.StartsWith("ETen", StringComparison.Ordinal) ? 950
                : name.Contains("RKSJ") ? 932
                : name.StartsWith("KSC", StringComparison.Ordinal) ? 949
                : name.StartsWith("EUC", StringComparison.Ordinal) ? 51932 : 0;
            try
            {
                if (page != 0) codePage = Encoding.GetEncoding(page);
            }
            catch (ArgumentException)
            {
            }
            catch (NotSupportedException)
            {
            }
            if (codePage == null) identity = true;
        }

        private static int Code(byte[] b)
        {
            int v = 0;
            foreach (byte x in b) v = (v << 8) | x;
            return v;
        }

        private static string Text(byte[] b)
        {
            if (b.Length == 1) return b[0] == 0 ? "" : ((char)b[0]).ToString();
            return Encoding.BigEndianUnicode.GetString(b, 0, b.Length & ~1);
        }

        private void Parse(byte[] data)
        {
            PdfLexer lx = new PdfLexer(data);
            PdfObj prev = null;
            while (lx.Next() != Tok.Eof)
            {
                if (lx.Type != Tok.Keyword)
                {
                    PdfObj o = lx.ParseObject(false);
                    if (o == null) continue;
                    PdfName pn = prev as PdfName;
                    if (pn != null && pn.Value == "WMode" && o is PdfNum) Vertical = ((PdfNum)o).Value == 1;
                    prev = o;
                    continue;
                }
                if (lx.IsKeyword("usecmap"))
                {
                    PdfName pn = prev as PdfName;
                    if (pn != null) UseNamed(pn.Value);
                }
                else if (lx.IsKeyword("begincodespacerange"))
                {
                    identity = false;
                    while (true)
                    {
                        byte[] lo = NextStr(lx), hi = lo == null ? null : NextStr(lx);
                        if (hi == null) break;
                        if (lo.Length > 0 && lo.Length <= 4) spaces.Add(new Space { Len = lo.Length, Lo = (uint)Code(lo), Hi = (uint)Code(hi) });
                    }
                }
                else if (lx.IsKeyword("begincidrange"))
                {
                    while (true)
                    {
                        byte[] lo = NextStr(lx), hi = lo == null ? null : NextStr(lx);
                        if (hi == null || lx.Next() != Tok.Num) break;
                        int a = Code(lo), b = Code(hi), cid = (int)lx.Num;
                        if (b - a >= SmallRange) cidRanges.Add(new Range { Lo = a, Hi = b, Cid = cid });
                        else
                            for (int c = a; c <= b; c++) cids[c] = cid + c - a;
                    }
                }
                else if (lx.IsKeyword("begincidchar"))
                {
                    while (true)
                    {
                        byte[] c = NextStr(lx);
                        if (c == null || lx.Next() != Tok.Num) break;
                        cids[Code(c)] = (int)lx.Num;
                    }
                }
                else if (lx.IsKeyword("beginbfchar"))
                {
                    while (true)
                    {
                        byte[] c = NextStr(lx);
                        if (c == null) break;
                        lx.Next();
                        if (lx.Type == Tok.Str) texts[Code(c)] = Text(lx.Str);
                        else if (lx.Type == Tok.Name) texts[Code(c)] = FontData.NameToUnicode(lx.Text, false);
                        else break;
                    }
                }
                else if (lx.IsKeyword("beginbfrange"))
                {
                    while (true)
                    {
                        byte[] lo = NextStr(lx), hi = lo == null ? null : NextStr(lx);
                        if (hi == null) break;
                        int a = Code(lo), b = Code(hi);
                        lx.Next();
                        if (lx.Type == Tok.Str)
                        {
                            string t = Text(lx.Str);
                            if (t.Length == 0) continue;
                            if (b - a >= SmallRange) textRanges.Add(new Range { Lo = a, Hi = b, Text = t });
                            else
                                for (int c = a; c <= b; c++) texts[c] = Shift(t, c - a);
                        }
                        else if (lx.Type == Tok.ArrOpen)
                        {
                            PdfArray arr = (PdfArray)lx.ParseObject(false);
                            for (int i = 0; i < arr.Count && a + i <= b; i++)
                            {
                                PdfStr s = arr[i] as PdfStr;
                                if (s != null) texts[a + i] = Text(s.Bytes);
                            }
                        }
                        else break;
                    }
                }
                prev = null;
            }
        }

        /// <summary>Some producers write the text with its bytes swapped, which turns "Mul" into what looks like Chinese.</summary>
        private void FixByteOrder()
        {
            int all = 0, swapped = 0;
            foreach (string t in texts.Values)
                foreach (char c in t)
                {
                    all++;
                    if ((c & 0xFF) == 0 && c >= 0x2000) swapped++;
                }
            if (swapped < 3 || swapped * 10 < all * 8) return;
            foreach (int code in new List<int>(texts.Keys))
            {
                char[] t = texts[code].ToCharArray();
                for (int i = 0; i < t.Length; i++) t[i] = (char)(t[i] << 8 | t[i] >> 8);
                texts[code] = new string(t);
            }
        }

        private static byte[] NextStr(PdfLexer lx) { return lx.Next() == Tok.Str ? lx.Str : null; }

        /// <summary>Reads one character code from a string shown with a composite font.</summary>
        public int Next(byte[] s, ref int p, out int len)
        {
            if (spaces.Count > 0)
            {
                uint v = 0;
                for (int n = 1; n <= 4 && p + n <= s.Length; n++)
                {
                    v = (v << 8) | s[p + n - 1];
                    foreach (Space r in spaces)
                    {
                        if (r.Len != n || !InSpace(v, r)) continue;
                        p += n;
                        len = n;
                        return (int)v;
                    }
                }
                int min = 4;
                foreach (Space r in spaces) min = Math.Min(min, r.Len);
                len = Math.Min(min, s.Length - p);
            }
            else if (codePage != null)
            {
                byte b = s[p];
                bool two = codePage.CodePage == 932 ? (b >= 0x81 && b <= 0x9F) || b >= 0xE0 : b >= 0x81;
                len = two && p + 1 < s.Length ? 2 : 1;
            }
            else len = Math.Min(2, s.Length - p);

            int code = 0;
            for (int i = 0; i < len; i++) code = (code << 8) | s[p + i];
            p += len;
            return code;
        }

        private static bool InSpace(uint v, Space r)
        {
            for (int i = 0; i < r.Len; i++)
            {
                uint b = (v >> (8 * i)) & 255;
                if (b < ((r.Lo >> (8 * i)) & 255) || b > ((r.Hi >> (8 * i)) & 255)) return false;
            }
            return true;
        }

        /// <summary>Byte length used when writing a code back.</summary>
        public int LengthOf(int code)
        {
            foreach (Space r in spaces)
                if ((r.Len == 4 || code < 1L << (8 * r.Len)) && InSpace((uint)code, r)) return r.Len;
            if (codePage != null) return code > 255 ? 2 : 1;
            return 2;
        }

        public int Cid(int code)
        {
            int c;
            if (cids.TryGetValue(code, out c)) return c;
            for (int i = cidRanges.Count - 1; i >= 0; i--)
                if (code >= cidRanges[i].Lo && code <= cidRanges[i].Hi) return cidRanges[i].Cid + code - cidRanges[i].Lo;
            return identity || (cids.Count == 0 && cidRanges.Count == 0) ? code : 0;
        }

        /// <summary>Text for a code; null when the map says nothing about it.</summary>
        public string TextOf(int code)
        {
            string t;
            if (texts.TryGetValue(code, out t)) return t;
            for (int i = textRanges.Count - 1; i >= 0; i--)
            {
                Range r = textRanges[i];
                if (code < r.Lo || code > r.Hi) continue;
                return Shift(r.Text, code - r.Lo);
            }
            if (unicodeCodes) return code >= 0x10000 ? Encoding.BigEndianUnicode.GetString(new[] { (byte)(code >> 24), (byte)(code >> 16), (byte)(code >> 8), (byte)code }) : ((char)code).ToString();
            if (codePage != null) return codePage.GetString(code > 255 ? new[] { (byte)(code >> 8), (byte)code } : new[] { (byte)code });
            return null;
        }

        private static string Shift(string t, int by)
        {
            if (by == 0) return t;
            int n = t.Length;
            if (n >= 2 && char.IsSurrogatePair(t, n - 2))
            {
                int cp = char.ConvertToUtf32(t, n - 2) + by;
                return cp > 0x10FFFF ? null : t.Substring(0, n - 2) + char.ConvertFromUtf32(cp);
            }
            return t.Substring(0, n - 1) + (char)(t[n - 1] + by);
        }

        /// <summary>Every code that has text, for building the reverse map.</summary>
        public IEnumerable<int> CodesWithText()
        {
            foreach (int c in texts.Keys) yield return c;
            foreach (Range r in textRanges)
                for (int c = r.Lo; c <= r.Hi && c - r.Lo < 65536; c++) yield return c;
        }

        /// <summary>Encodes text for the predefined CJK maps; -1 when impossible.</summary>
        public int CodeForText(string s)
        {
            if (unicodeCodes) return s.Length == 1 ? s[0] : -1;
            if (codePage == null) return -1;
            byte[] b = codePage.GetBytes(s);
            if (b.Length < 1 || b.Length > 2 || codePage.GetString(b) != s) return -1;
            return b.Length == 1 ? b[0] : (b[0] << 8) | b[1];
        }
    }
}
