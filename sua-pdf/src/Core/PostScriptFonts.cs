using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>Just enough of a CFF font to know which glyphs it contains and how codes map to names.</summary>
    public sealed class CffFont
    {
        private readonly byte[] d;
        private List<int[]> charStrings;

        public bool IsCid { get; private set; }

        /// <summary>Glyph index by name (name keyed fonts).</summary>
        public readonly Dictionary<string, int> ByName = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Glyph index by CID (CID keyed fonts).</summary>
        public readonly Dictionary<int, int> ByCid = new Dictionary<int, int>();

        /// <summary>Glyph names by index (name keyed fonts).</summary>
        public readonly List<string> Names = new List<string>();

        public readonly string[] Encoding = new string[256];

        private CffFont(byte[] data) { d = data; }

        public static CffFont Parse(byte[] data)
        {
            try
            {
                CffFont f = new CffFont(data);
                f.Read();
                return f;
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (PdfException)
            {
                return null;
            }
        }

        public int Count { get { return charStrings.Count; } }

        /// <summary>A lone "endchar" (or nothing) means the subsetter blanked the glyph.</summary>
        /// <summary>A lone "endchar", perhaps after a width, draws nothing; a short call to a subroutine does.</summary>
        public bool HasOutline(int gid)
        {
            if (gid < 0 || gid >= charStrings.Count) return false;
            int off = charStrings[gid][0], len = charStrings[gid][1];
            if (len == 0) return false;
            return len > 6 || Array.IndexOf(d, (byte)10, off, len) >= 0 || Array.IndexOf(d, (byte)29, off, len) >= 0;
        }

        private int U16(int p) { return (d[p] << 8) | d[p + 1]; }

        private List<int[]> Index(ref int p)
        {
            List<int[]> r = new List<int[]>();
            int n = U16(p);
            p += 2;
            if (n == 0) return r;
            int size = d[p++], baseOff = p + (n + 1) * size - 1, prev = Offset(p, size);
            for (int i = 1; i <= n; i++)
            {
                int o = Offset(p + i * size, size);
                if (o < prev || baseOff + o > d.Length) throw new PdfException("CFF hỏng");
                r.Add(new[] { baseOff + prev, o - prev });
                prev = o;
            }
            p = baseOff + prev;
            return r;
        }

        private int Offset(int p, int size)
        {
            int v = 0;
            for (int i = 0; i < size; i++) v = (v << 8) | d[p + i];
            return v;
        }

        private Dictionary<int, double[]> TopDict(int p, int len)
        {
            Dictionary<int, double[]> r = new Dictionary<int, double[]>();
            List<double> st = new List<double>();
            int end = p + len;
            while (p < end)
            {
                int b = d[p++];
                if (b <= 21)
                {
                    if (b == 12) b = 1200 + d[p++];
                    r[b] = st.ToArray();
                    st.Clear();
                }
                else if (b == 28)
                {
                    st.Add((short)U16(p));
                    p += 2;
                }
                else if (b == 29)
                {
                    st.Add((d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]);
                    p += 4;
                }
                else if (b == 30)
                {
                    while (p < end)
                    {
                        int v = d[p++];
                        if ((v & 15) == 15 || (v >> 4) == 15) break;
                    }
                    st.Add(0);
                }
                else if (b >= 32 && b <= 246) st.Add(b - 139);
                else if (b >= 247 && b <= 250) st.Add((b - 247) * 256 + d[p++] + 108);
                else if (b >= 251 && b <= 254) st.Add(-(b - 251) * 256 - d[p++] - 108);
            }
            return r;
        }

        private void Read()
        {
            int p = d[2];
            Index(ref p);
            List<int[]> tops = Index(ref p), strings = Index(ref p);
            if (tops.Count == 0) throw new PdfException("CFF hỏng");
            Dictionary<int, double[]> top = TopDict(tops[0][0], tops[0][1]);
            double[] v;
            if (!top.TryGetValue(17, out v) || v.Length == 0) throw new PdfException("CFF hỏng");
            int cs = (int)v[0];
            charStrings = Index(ref cs);
            IsCid = top.ContainsKey(1230);

            int[] sids = new int[charStrings.Count];
            int charset = top.TryGetValue(15, out v) && v.Length > 0 ? (int)v[0] : 0;
            if (charset > 2) ReadCharset(charset, sids);
            else
                for (int i = 0; i < sids.Length; i++) sids[i] = i;

            if (IsCid)
            {
                for (int g = 0; g < sids.Length; g++)
                    if (!ByCid.ContainsKey(sids[g])) ByCid[sids[g]] = g;
                return;
            }
            for (int g = 0; g < sids.Length; g++)
            {
                string name = SidName(sids[g], strings);
                Names.Add(name);
                if (name != null && !ByName.ContainsKey(name)) ByName[name] = g;
            }

            int enc = top.TryGetValue(16, out v) && v.Length > 0 ? (int)v[0] : 0;
            if (enc == 0) Array.Copy(FontData.Encodings["Standard"], Encoding, 256);
            else if (enc == 1) Array.Copy(FontData.Encodings["MacExpert"], Encoding, 256);
            else ReadEncoding(enc, strings);
        }

        private void ReadCharset(int p, int[] sids)
        {
            int format = d[p++], g = 1;
            while (g < sids.Length)
            {
                int first = U16(p);
                p += 2;
                int left = 0;
                if (format == 1) left = d[p++];
                else if (format == 2)
                {
                    left = U16(p);
                    p += 2;
                }
                for (int i = 0; i <= left && g < sids.Length; i++) sids[g++] = first + i;
            }
        }

        private void ReadEncoding(int p, List<int[]> strings)
        {
            int format = d[p++], n = d[p++];
            if ((format & 127) == 0)
            {
                for (int i = 0; i < n; i++)
                {
                    int code = d[p++];
                    if (i + 1 < Names.Count) Encoding[code] = Names[i + 1];
                }
            }
            else
            {
                int g = 1;
                for (int i = 0; i < n; i++)
                {
                    int first = d[p++], left = d[p++];
                    for (int k = 0; k <= left; k++, g++)
                        if (first + k < 256 && g < Names.Count) Encoding[first + k] = Names[g];
                }
            }
            if ((format & 128) == 0) return;
            int sups = d[p++];
            for (int i = 0; i < sups; i++, p += 3) Encoding[d[p]] = SidName(U16(p + 1), strings);
        }

        private string SidName(int sid, List<int[]> strings)
        {
            if (sid < FontData.CffStandard.Count) return FontData.CffStandard[sid];
            int i = sid - FontData.CffStandard.Count;
            return i < strings.Count ? PdfLexer.Latin1(d, strings[i][0], strings[i][1]) : null;
        }
    }

    /// <summary>Glyph names and built-in encoding of a Type 1 font program.</summary>
    public sealed class Type1Font
    {
        public readonly HashSet<string> Glyphs = new HashSet<string>(StringComparer.Ordinal);
        public readonly string[] Encoding = new string[256];

        public static Type1Font Parse(byte[] data)
        {
            Type1Font f = new Type1Font();
            byte[] d = StripPfb(data);
            int ee = PdfDocument.IndexOf(d, "eexec", 0, d.Length);
            if (ee < 0) return null;
            f.ReadEncoding(d, ee);
            int p = ee + 5;
            while (p < d.Length && PdfLexer.IsWhite(d[p])) p++;
            f.ReadCharStrings(Decrypt(d, p));
            return f.Glyphs.Count == 0 ? null : f;
        }

        private static byte[] StripPfb(byte[] d)
        {
            if (d.Length < 6 || d[0] != 0x80) return d;
            ByteWriter w = new ByteWriter();
            int p = 0;
            while (p + 6 <= d.Length && d[p] == 0x80 && d[p + 1] != 3)
            {
                int n = d[p + 2] | (d[p + 3] << 8) | (d[p + 4] << 16) | (d[p + 5] << 24);
                if (n < 0 || p + 6 + n > d.Length) n = d.Length - p - 6;
                w.Bytes(d, p + 6, n);
                p += 6 + n;
            }
            return w.ToArray();
        }

        private static byte[] Decrypt(byte[] d, int p)
        {
            bool hex = p + 4 <= d.Length;
            for (int i = p; i < p + 4 && hex; i++) hex = PdfLexer.HexVal(d[i]) >= 0;
            byte[] c;
            if (hex)
            {
                List<byte> o = new List<byte>();
                int hi = -1;
                for (; p < d.Length; p++)
                {
                    int v = PdfLexer.HexVal(d[p]);
                    if (v < 0) continue;
                    if (hi < 0) hi = v;
                    else
                    {
                        o.Add((byte)(hi * 16 + v));
                        hi = -1;
                    }
                }
                c = o.ToArray();
            }
            else
            {
                c = new byte[d.Length - p];
                Buffer.BlockCopy(d, p, c, 0, c.Length);
            }
            int r = 55665;
            for (int i = 0; i < c.Length; i++)
            {
                byte x = c[i];
                c[i] = (byte)(x ^ (r >> 8));
                r = ((x + r) * 52845 + 22719) & 0xFFFF;
            }
            return c;
        }

        private void ReadEncoding(byte[] d, int end)
        {
            int p = PdfDocument.IndexOf(d, "/Encoding", 0, end);
            if (p < 0) return;
            PdfLexer lx = new PdfLexer(d, p + 9, end);
            lx.Next();
            if (lx.IsKeyword("StandardEncoding"))
            {
                Array.Copy(FontData.Encodings["Standard"], Encoding, 256);
                return;
            }
            while (lx.Next() != Tok.Eof)
            {
                if (lx.IsKeyword("def") || lx.IsKeyword("readonly")) return;
                if (!lx.IsKeyword("dup")) continue;
                if (lx.Next() != Tok.Num) continue;
                int code = (int)lx.Num;
                if (lx.Next() == Tok.Name && code >= 0 && code < 256) Encoding[code] = lx.Text;
            }
        }

        private void ReadCharStrings(byte[] d)
        {
            int p = PdfDocument.IndexOf(d, "/CharStrings", 0, d.Length);
            if (p < 0) return;
            p += 12;
            // Entries look like "/name 123 RD <123 bytes> ND".
            while (p < d.Length)
            {
                while (p < d.Length && d[p] != '/')
                {
                    if (d[p] == 'e' && p + 3 < d.Length && d[p + 1] == 'n' && d[p + 2] == 'd' && !PdfLexer.IsRegular(d[p + 3])) return;
                    p++;
                }
                int s = ++p;
                while (p < d.Length && PdfLexer.IsRegular(d[p])) p++;
                string name = PdfLexer.Latin1(d, s, Math.Max(0, p - s));
                while (p < d.Length && PdfLexer.IsWhite(d[p])) p++;
                int n = 0;
                bool digits = false;
                while (p < d.Length && d[p] >= '0' && d[p] <= '9')
                {
                    n = n * 10 + d[p++] - '0';
                    digits = true;
                }
                if (!digits) continue;
                while (p < d.Length && PdfLexer.IsWhite(d[p])) p++;
                while (p < d.Length && PdfLexer.IsRegular(d[p])) p++;
                p += 1 + n;
                if (n > 0) Glyphs.Add(name);
            }
        }
    }
}
