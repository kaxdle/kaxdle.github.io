using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>Reads TrueType/OpenType files: character map, metrics, names, and writes subsets for embedding.</summary>
    public sealed class TrueTypeFont
    {
        private struct Table
        {
            public int Off, Len;
        }

        private readonly byte[] d;
        private readonly Dictionary<string, Table> tables = new Dictionary<string, Table>(StringComparer.Ordinal);
        private int locaFormat, hMetrics;
        private Dictionary<int, int> unicode, symbol, mac;
        private Dictionary<int, string> gidToText;
        private Dictionary<string, int> postNames;
        private bool cmapRead;

        public int UnitsPerEm { get; private set; }
        public int NumGlyphs { get; private set; }
        public int Ascender { get; private set; }
        public int Descender { get; private set; }
        public int Weight { get; private set; }
        public int EmbeddingFlags { get; private set; }
        /// <summary>Whether the font says that its letters have serifs; null when it does not say.</summary>
        public bool? Serif { get; private set; }
        public int CapHeight { get; private set; }
        public bool IsItalic { get; private set; }
        public bool IsBold { get; private set; }
        public bool IsFixedPitch { get; private set; }
        public double ItalicAngle { get; private set; }
        public int[] BBox { get; private set; }
        public string Family { get; private set; }
        public string SubFamily { get; private set; }
        public string FullName { get; private set; }
        public string PostScriptName { get; private set; }

        /// <summary>
        /// The names are those the font was made with. Programs that cut a font down often drop them, or put their own name
        /// with a tag there, and then the rest of what the font says about itself is not to be trusted either.
        /// </summary>
        public bool HasOwnName { get; private set; }

        /// <summary>TrueType outlines ("glyf"); false for CFF based OpenType.</summary>
        public bool HasGlyf { get { return tables.ContainsKey("glyf") && tables.ContainsKey("loca"); } }

        private TrueTypeFont(byte[] data) { d = data; }

        /// <summary>Returns null when the data is not a usable font.</summary>
        public static TrueTypeFont Parse(byte[] data, int face)
        {
            try
            {
                TrueTypeFont f = new TrueTypeFont(data);
                return f.Read(face) ? f : null;
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        public static int FaceCount(byte[] data)
        {
            if (data.Length >= 12 && data[0] == 't' && data[1] == 't' && data[2] == 'c' && data[3] == 'f') return (data[8] << 24) | (data[9] << 16) | (data[10] << 8) | data[11];
            return 1;
        }

        private int U16(int p) { return (d[p] << 8) | d[p + 1]; }
        private int S16(int p) { return (short)U16(p); }
        private int I32(int p) { return (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; }

        private bool Read(int face)
        {
            int p = 0;
            if (d.Length < 12) return false;
            if (d[0] == 't' && d[1] == 't' && d[2] == 'c') p = I32(12 + face * 4);
            int tag = I32(p);
            if (tag != 0x00010000 && tag != 0x74727565 && tag != 0x4F54544F && tag != 0x00020000) return false;
            int n = U16(p + 4);
            for (int i = 0; i < n; i++)
            {
                int e = p + 12 + i * 16;
                if (e + 16 > d.Length) break;
                Table t = new Table { Off = I32(e + 8), Len = I32(e + 12) };
                if (t.Off < 0 || t.Len < 0 || t.Off >= d.Length) continue;
                if (t.Off + (long)t.Len > d.Length) t.Len = d.Length - t.Off;
                tables[PdfLexer.Latin1(d, e, 4)] = t;
            }

            UnitsPerEm = 1000;
            Table h;
            if (tables.TryGetValue("head", out h) && h.Len >= 54)
            {
                UnitsPerEm = Math.Max(16, U16(h.Off + 18));
                locaFormat = S16(h.Off + 50);
                BBox = new[] { S16(h.Off + 36), S16(h.Off + 38), S16(h.Off + 40), S16(h.Off + 42) };
                int style = U16(h.Off + 44);
                IsBold = (style & 1) != 0;
                IsItalic = (style & 2) != 0;
            }
            if (tables.TryGetValue("maxp", out h) && h.Len >= 6) NumGlyphs = U16(h.Off + 4);
            if (tables.TryGetValue("hhea", out h) && h.Len >= 36)
            {
                Ascender = S16(h.Off + 4);
                Descender = S16(h.Off + 6);
                hMetrics = U16(h.Off + 34);
            }
            Weight = IsBold ? 700 : 400;
            if (tables.TryGetValue("OS/2", out h) && h.Len >= 78)
            {
                Weight = U16(h.Off + 4);
                EmbeddingFlags = U16(h.Off + 8);
                int cls = d[h.Off + 30], kind = d[h.Off + 32], feet = d[h.Off + 33];
                if (kind == 2 && feet >= 2 && feet <= 15) Serif = feet <= 10;
                else if (cls >= 1 && cls <= 8) Serif = cls != 8;
                int sel = U16(h.Off + 62);
                IsItalic |= (sel & 1) != 0;
                IsBold |= (sel & 32) != 0;
                if (h.Len >= 90 && U16(h.Off) >= 2) CapHeight = S16(h.Off + 88);
            }
            if (tables.TryGetValue("post", out h) && h.Len >= 16)
            {
                ItalicAngle = I32(h.Off + 4) / 65536.0;
                IsFixedPitch = I32(h.Off + 12) != 0;
            }
            ReadNames();
            JudgeWeight();
            return NumGlyphs > 0 || tables.ContainsKey("CFF ") || tables.ContainsKey("cmap");
        }

        private void ReadNames()
        {
            Table t;
            if (!tables.TryGetValue("name", out t) || t.Len < 6) return;
            int count = U16(t.Off + 2), strings = t.Off + U16(t.Off + 4);
            Dictionary<int, string> best = new Dictionary<int, string>();
            Dictionary<int, int> rank = new Dictionary<int, int>();
            for (int i = 0; i < count; i++)
            {
                int e = t.Off + 6 + i * 12;
                if (e + 12 > d.Length) break;
                int plat = U16(e), lang = U16(e + 4), id = U16(e + 6), len = U16(e + 8), off = strings + U16(e + 10);
                if (id > 17 || off + len > d.Length) continue;
                int r = plat == 3 && lang == 0x409 ? 3 : plat == 3 || plat == 0 ? 2 : plat == 1 && lang == 0 ? 1 : 0;
                int old;
                if (r == 0 || (rank.TryGetValue(id, out old) && old >= r)) continue;
                rank[id] = r;
                best[id] = plat == 1 ? PdfLexer.Latin1(d, off, len) : Encoding.BigEndianUnicode.GetString(d, off, len & ~1);
            }
            Family = Pick(best, 16, 1);
            SubFamily = Pick(best, 17, 2);
            FullName = Pick(best, 4, 4);
            PostScriptName = Pick(best, 6, 6);
        }

        /// <summary>A few regular fonts are marked bold by mistake, so what the names say comes first.</summary>
        private void JudgeWeight()
        {
            bool marked = IsBold || Weight >= 600;
            string name = Family + " " + SubFamily + " " + FullName + " " + PostScriptName;
            HasOwnName = IsRealName(PostScriptName) || (string.IsNullOrEmpty(PostScriptName) && IsRealName(FullName ?? Family));
            IsBold = PdfFont.SaysBold(name) || (marked && (!HasOwnName || Array.IndexOf(PlainStyles, SubFamily) < 0));
        }

        private static readonly string[] PlainStyles = { "Regular", "Normal", "Roman", "Book", "Light", "Medium", "Italic", "Oblique" };

        /// <summary>False for names that mark a subset, and for made-up ones like "font0000000012345678" or ".".</summary>
        private static bool IsRealName(string name)
        {
            if (string.IsNullOrEmpty(name) || PdfFont.PlainName(name) != name) return false;
            int letters = 0, digits = 0;
            foreach (char c in name)
            {
                if (char.IsLetter(c)) letters++;
                digits = char.IsDigit(c) ? digits + 1 : 0;
                if (digits > 4) return false;
            }
            return letters > 2 && !name.StartsWith("untitled", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("unnamed", StringComparison.OrdinalIgnoreCase);
        }

        private static string Pick(Dictionary<int, string> m, int a, int b)
        {
            string s;
            if (m.TryGetValue(a, out s) && s.Trim().Length > 0) return s.Trim();
            return m.TryGetValue(b, out s) ? s.Trim() : null;
        }

        // ---------------------------------------------------------------- character map

        private void ReadCmap()
        {
            if (cmapRead) return;
            cmapRead = true;
            Table t;
            if (!tables.TryGetValue("cmap", out t)) return;
            int n = U16(t.Off + 2), uniRank = 0;
            for (int i = 0; i < n; i++)
            {
                int e = t.Off + 4 + i * 8;
                if (e + 8 > d.Length) break;
                int plat = U16(e), enc = U16(e + 2), off = t.Off + I32(e + 4);
                if (off < 0 || off + 6 > d.Length) continue;
                try
                {
                    if (plat == 3 && enc == 0) symbol = ReadSubtable(off);
                    else if (plat == 1 && enc == 0) mac = ReadSubtable(off);
                    else
                    {
                        int r = plat == 3 && enc == 10 ? 4 : plat == 3 && enc == 1 ? 3 : plat == 0 && enc != 5 ? (enc >= 4 ? 2 : 1) : 0;
                        if (r <= uniRank) continue;
                        Dictionary<int, int> m = ReadSubtable(off);
                        if (m == null) continue;
                        unicode = m;
                        uniRank = r;
                    }
                }
                catch (IndexOutOfRangeException)
                {
                }
            }
        }

        private Dictionary<int, int> ReadSubtable(int p)
        {
            Dictionary<int, int> m = new Dictionary<int, int>();
            int format = U16(p);
            if (format == 0)
            {
                for (int i = 0; i < 256 && p + 6 + i < d.Length; i++)
                    if (d[p + 6 + i] != 0) m[i] = d[p + 6 + i];
            }
            else if (format == 4)
            {
                int seg = U16(p + 6) / 2, ends = p + 14, starts = ends + seg * 2 + 2, deltas = starts + seg * 2, ranges = deltas + seg * 2;
                for (int s = 0; s < seg; s++)
                {
                    int end = U16(ends + s * 2), start = U16(starts + s * 2), delta = U16(deltas + s * 2), ro = U16(ranges + s * 2);
                    for (int c = start; c <= end && c != 0xFFFF; c++)
                    {
                        int g;
                        if (ro == 0) g = (c + delta) & 0xFFFF;
                        else
                        {
                            int q = ranges + s * 2 + ro + (c - start) * 2;
                            if (q + 1 >= d.Length) break;
                            g = U16(q);
                            if (g != 0) g = (g + delta) & 0xFFFF;
                        }
                        if (g != 0) m[c] = g;
                    }
                }
            }
            else if (format == 6)
            {
                int first = U16(p + 6), count = U16(p + 8);
                for (int i = 0; i < count; i++)
                {
                    int g = U16(p + 10 + i * 2);
                    if (g != 0) m[first + i] = g;
                }
            }
            else if (format == 12)
            {
                int groups = I32(p + 12);
                for (int i = 0; i < groups; i++)
                {
                    int e = p + 16 + i * 12, start = I32(e), end = I32(e + 4), g = I32(e + 8);
                    if (start < 0 || end > 0x10FFFF || end - start > 0xFFFF) continue;
                    for (int c = start; c <= end; c++) m[c] = g + c - start;
                }
            }
            else return null;
            return m;
        }

        private static int Find(Dictionary<int, int> m, int key)
        {
            int g;
            return m != null && m.TryGetValue(key, out g) ? g : 0;
        }

        public int GidFromUnicode(int cp)
        {
            ReadCmap();
            return Find(unicode, cp);
        }

        public bool HasUnicodeMap
        {
            get
            {
                ReadCmap();
                return unicode != null && unicode.Count > 0;
            }
        }

        public int GidFromSymbol(int code)
        {
            ReadCmap();
            int g = Find(symbol, code);
            for (int hi = 0xF000; g == 0 && hi <= 0xF200; hi += 0x100) g = Find(symbol, hi + code);
            return g;
        }

        public int GidFromMac(int code)
        {
            ReadCmap();
            return Find(mac, code);
        }

        public int GidFromName(string name)
        {
            if (postNames == null) ReadPost();
            int g;
            return postNames.TryGetValue(name, out g) ? g : 0;
        }

        private void ReadPost()
        {
            postNames = new Dictionary<string, int>(StringComparer.Ordinal);
            Table t;
            if (!tables.TryGetValue("post", out t) || t.Len < 32) return;
            int version = I32(t.Off);
            if (version == 0x00010000)
            {
                for (int i = 0; i < 258; i++) postNames[FontData.MacGlyphs[i]] = i;
                return;
            }
            if (version != 0x00020000 || t.Len < 34) return;
            int n = U16(t.Off + 32), p = t.Off + 34 + n * 2, end = t.Off + t.Len;
            List<string> extra = new List<string>();
            while (p < end)
            {
                int len = d[p++];
                if (p + len > end) break;
                extra.Add(PdfLexer.Latin1(d, p, len));
                p += len;
            }
            for (int g = 0; g < n && t.Off + 35 + g * 2 < end; g++)
            {
                int i = U16(t.Off + 34 + g * 2);
                string name = i < 258 ? FontData.MacGlyphs[i] : i - 258 < extra.Count ? extra[i - 258] : null;
                if (name != null && !postNames.ContainsKey(name)) postNames[name] = g;
            }
        }

        /// <summary>Text for a glyph index, from the character map or the glyph name; null when unknown.</summary>
        public string TextFromGid(int gid)
        {
            if (gidToText == null)
            {
                ReadCmap();
                gidToText = new Dictionary<int, string>();
                if (unicode != null)
                    foreach (KeyValuePair<int, int> kv in unicode)
                    {
                        string old;
                        if (kv.Key < 32 || (kv.Key >= 0xD800 && kv.Key <= 0xF8FF)) continue;
                        if (!gidToText.TryGetValue(kv.Value, out old) || kv.Key < char.ConvertToUtf32(old, 0)) gidToText[kv.Value] = char.ConvertFromUtf32(kv.Key);
                    }
                if (postNames == null) ReadPost();
                foreach (KeyValuePair<string, int> kv in postNames)
                {
                    if (gidToText.ContainsKey(kv.Value)) continue;
                    string u = FontData.NameToUnicode(kv.Key, false);
                    if (u != null) gidToText[kv.Value] = u;
                }
            }
            string s;
            return gidToText.TryGetValue(gid, out s) ? s : null;
        }

        // ---------------------------------------------------------------- glyphs

        private bool GlyphRange(int gid, out int off, out int len)
        {
            off = len = 0;
            Table loca, glyf;
            if (gid < 0 || gid >= NumGlyphs || !tables.TryGetValue("loca", out loca) || !tables.TryGetValue("glyf", out glyf)) return false;
            int a, b;
            if (locaFormat == 0)
            {
                int p = loca.Off + gid * 2;
                if (p + 4 > loca.Off + loca.Len) return false;
                a = U16(p) * 2;
                b = U16(p + 2) * 2;
            }
            else
            {
                int p = loca.Off + gid * 4;
                if (p + 8 > loca.Off + loca.Len) return false;
                a = I32(p);
                b = I32(p + 4);
            }
            if (a < 0 || b <= a || a >= glyf.Len) return false;
            off = glyf.Off + a;
            len = Math.Min(b, glyf.Len) - a;
            return true;
        }

        /// <summary>Bounding box of a glyph in font units; false for blank glyphs and CFF outlines.</summary>
        public bool GlyphBox(int gid, out RectD box)
        {
            int off, len;
            box = RectD.Empty;
            if (!HasGlyf || !GlyphRange(gid, out off, out len) || len < 10) return false;
            box = new RectD(S16(off + 2), S16(off + 4), S16(off + 6), S16(off + 8));
            return true;
        }

        public bool HasOutline(int gid)
        {
            if (HasGlyf) return Draws(gid, 0);
            CffFont c = Cff;
            return c != null && c.HasOutline(gid);
        }

        /// <summary>A glyph can also be put together from parts that are all empty, like a no-break space made from the space.</summary>
        private bool Draws(int gid, int depth)
        {
            int off, len;
            if (!GlyphRange(gid, out off, out len)) return false;
            if (len < 10 || S16(off) >= 0 || depth > 8) return len < 10 || S16(off) != 0;
            foreach (int part in Parts(off, len))
                if (Draws(part, depth + 1)) return true;
            return false;
        }

        /// <summary>Glyphs that a composite glyph is made of.</summary>
        private IEnumerable<int> Parts(int off, int len)
        {
            int p = off + 10, flags;
            do
            {
                if (p + 4 > off + len) yield break;
                flags = U16(p);
                yield return U16(p + 2);
                p += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
            }
            while ((flags & 0x20) != 0);
        }

        private CffFont cff;
        private bool cffRead;

        public CffFont Cff
        {
            get
            {
                Table t;
                if (!cffRead && tables.TryGetValue("CFF ", out t))
                {
                    byte[] b = new byte[t.Len];
                    Buffer.BlockCopy(d, t.Off, b, 0, t.Len);
                    cff = CffFont.Parse(b);
                }
                cffRead = true;
                return cff;
            }
        }

        /// <summary>Advance width in 1/1000 em.</summary>
        public double Advance(int gid)
        {
            Table t;
            if (hMetrics == 0 || !tables.TryGetValue("hmtx", out t)) return 0;
            int p = t.Off + Math.Min(gid, hMetrics - 1) * 4;
            return p + 2 > d.Length ? 0 : U16(p) * 1000.0 / UnitsPerEm;
        }

        // ---------------------------------------------------------------- subsetting

        /// <summary>
        /// Font file with only the given glyphs (and the parts of composite glyphs). Glyph numbers
        /// stay the same so character codes in the document never have to be remapped.
        /// </summary>
        public byte[] Subset(IEnumerable<int> gids)
        {
            SortedSet<int> keep = new SortedSet<int> { 0 };
            Stack<int> todo = new Stack<int>(gids);
            while (todo.Count > 0)
            {
                int g = todo.Pop(), off, len;
                if (g < 0 || g >= NumGlyphs || (!keep.Add(g) && g != 0)) continue;
                if (!GlyphRange(g, out off, out len) || len < 10 || S16(off) >= 0) continue;
                foreach (int part in Parts(off, len))
                    if (!keep.Contains(part)) todo.Push(part);
            }

            int count = keep.Max + 1;
            ByteWriter glyf = new ByteWriter(), loca = new ByteWriter();
            for (int g = 0; g < count; g++)
            {
                Be32(loca, glyf.Length);
                int off, len;
                if (!keep.Contains(g) || !GlyphRange(g, out off, out len)) continue;
                glyf.Bytes(d, off, len);
                while ((glyf.Length & 3) != 0) glyf.Byte(0);
            }
            Be32(loca, glyf.Length);

            int metrics = Math.Min(hMetrics, count);
            SortedDictionary<string, byte[]> o = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string k in new[] { "cvt ", "fpgm", "prep", "head", "hhea", "maxp" })
                if (tables.ContainsKey(k)) o[k] = Copy(k);
            o["glyf"] = glyf.Length == 0 ? new byte[4] : glyf.ToArray();
            o["loca"] = loca.ToArray();
            Table hm = tables["hmtx"];
            byte[] hmtx = new byte[metrics * 4 + (count - metrics) * 2];
            Buffer.BlockCopy(d, hm.Off, hmtx, 0, Math.Min(metrics * 4, hm.Len));
            for (int g = metrics; g < count; g++)
            {
                int src = hm.Off + hMetrics * 4 + (g - hMetrics) * 2;
                if (src + 2 > hm.Off + hm.Len) break;
                hmtx[metrics * 4 + (g - metrics) * 2] = d[src];
                hmtx[metrics * 4 + (g - metrics) * 2 + 1] = d[src + 1];
            }
            o["hmtx"] = hmtx;
            Put32(o["head"], 8, 0);
            Put16(o["head"], 50, 1);
            Put16(o["maxp"], 4, count);
            Put16(o["hhea"], 34, metrics);
            return Assemble(o);
        }

        private byte[] Copy(string name)
        {
            Table t = tables[name];
            byte[] b = new byte[t.Len];
            Buffer.BlockCopy(d, t.Off, b, 0, t.Len);
            return b;
        }

        private static void Be32(ByteWriter w, int v) { w.Byte((byte)(v >> 24)).Byte((byte)(v >> 16)).Byte((byte)(v >> 8)).Byte((byte)v); }

        private static void Put16(byte[] b, int p, int v)
        {
            b[p] = (byte)(v >> 8);
            b[p + 1] = (byte)v;
        }

        private static void Put32(byte[] b, int p, uint v)
        {
            b[p] = (byte)(v >> 24);
            b[p + 1] = (byte)(v >> 16);
            b[p + 2] = (byte)(v >> 8);
            b[p + 3] = (byte)v;
        }

        private static uint Checksum(byte[] b, int len)
        {
            uint s = 0;
            for (int i = 0; i < len; i++) s = unchecked(s + ((uint)b[i] << (24 - 8 * (i & 3))));
            return s;
        }

        /// <summary>Wraps loose tables into a font file that <see cref="Parse"/> can read.</summary>
        public static byte[] Pack(IEnumerable<KeyValuePair<string, byte[]>> tables)
        {
            SortedDictionary<string, byte[]> t = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, byte[]> kv in tables) t[kv.Key] = kv.Value;
            return Directory(t);
        }

        private static byte[] Assemble(SortedDictionary<string, byte[]> t)
        {
            byte[] r = Directory(t);
            int headOff = 12 + t.Count * 16;
            foreach (KeyValuePair<string, byte[]> kv in t)
            {
                if (kv.Key == "head") break;
                headOff += (kv.Value.Length + 3) & ~3;
            }
            Put32(r, headOff + 8, unchecked(0xB1B0AFBAu - Checksum(r, r.Length)));
            return r;
        }

        private static byte[] Directory(SortedDictionary<string, byte[]> t)
        {
            int n = t.Count, pow = 1, log = 0;
            while (pow * 2 <= n)
            {
                pow *= 2;
                log++;
            }
            ByteWriter w = new ByteWriter();
            Be32(w, 0x00010000);
            w.Byte(n >> 8).Byte(n).Byte(pow * 16 >> 8).Byte(pow * 16).Byte(0).Byte(log).Byte((n - pow) * 16 >> 8).Byte((n - pow) * 16);
            int off = 12 + n * 16;
            foreach (KeyValuePair<string, byte[]> kv in t)
            {
                w.Raw(kv.Key);
                Be32(w, unchecked((int)Checksum(kv.Value, kv.Value.Length)));
                Be32(w, off);
                Be32(w, kv.Value.Length);
                off += (kv.Value.Length + 3) & ~3;
            }
            foreach (byte[] b in t.Values)
            {
                w.Bytes(b);
                while ((w.Length & 3) != 0) w.Byte(0);
            }
            return w.ToArray();
        }
    }
}
