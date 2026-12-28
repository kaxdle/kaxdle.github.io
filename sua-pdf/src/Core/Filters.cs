using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace SuaPdf.Core
{
    /// <summary>Lossless stream filters. Damaged data yields whatever could be decoded instead of failing.</summary>
    public static class Filters
    {
        public static bool IsImageFilter(string name)
        {
            switch (name)
            {
                case "DCTDecode":
                case "DCT":
                case "JPXDecode":
                case "JBIG2Decode":
                case "CCITTFaxDecode":
                case "CCF":
                    return true;
            }
            return false;
        }

        public static byte[] Decode(string filter, byte[] data, PdfDict parms, PdfDocument doc)
        {
            switch (filter)
            {
                case "FlateDecode":
                case "Fl":
                    return Predict(Inflate(data), parms, doc);
                case "LZWDecode":
                case "LZW":
                    return Predict(Lzw(data, parms == null || doc.GetInt(parms, "EarlyChange", 1) != 0), parms, doc);
                case "ASCIIHexDecode":
                case "AHx":
                    return AsciiHex(data);
                case "ASCII85Decode":
                case "A85":
                    return Ascii85(data);
                case "RunLengthDecode":
                case "RL":
                    return RunLength(data);
                case "Crypt":
                    return data;
            }
            throw new PdfException("Bộ lọc không hỗ trợ: " + filter);
        }

        public static byte[] Inflate(byte[] data)
        {
            // Normal case: two byte zlib header, then raw deflate.
            int skip = 0;
            if (data.Length >= 2 && (data[0] & 0x0F) == 8 && ((data[0] << 8) | data[1]) % 31 == 0) skip = 2;
            byte[] r = InflateRaw(data, skip);
            if (r.Length == 0 && data.Length > 2) r = InflateRaw(data, skip == 2 ? 0 : 2);
            return r;
        }

        private static byte[] InflateRaw(byte[] data, int skip)
        {
            MemoryStream o = new MemoryStream(Math.Max(64, data.Length * 3));
            if (data.Length <= skip) return new byte[0];
            byte[] tmp = new byte[16384];
            try
            {
                using (DeflateStream z = new DeflateStream(new MemoryStream(data, skip, data.Length - skip), CompressionMode.Decompress))
                {
                    int n;
                    while ((n = z.Read(tmp, 0, tmp.Length)) > 0) o.Write(tmp, 0, n);
                }
            }
            catch (InvalidDataException)
            {
            }
            catch (IOException)
            {
            }
            return o.ToArray();
        }

        public static byte[] Deflate(byte[] data)
        {
            MemoryStream o = new MemoryStream(data.Length / 2 + 64);
            o.WriteByte(0x78);
            o.WriteByte(0x9C);
            using (DeflateStream z = new DeflateStream(o, CompressionLevel.Optimal, true)) z.Write(data, 0, data.Length);
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length;)
            {
                int end = Math.Min(data.Length, i + 3800);
                for (; i < end; i++)
                {
                    a += data[i];
                    b += a;
                }
                a %= 65521;
                b %= 65521;
            }
            o.WriteByte((byte)(b >> 8));
            o.WriteByte((byte)b);
            o.WriteByte((byte)(a >> 8));
            o.WriteByte((byte)a);
            return o.ToArray();
        }

        private static byte[] Predict(byte[] data, PdfDict parms, PdfDocument doc)
        {
            if (parms == null) return data;
            int predictor = doc.GetInt(parms, "Predictor", 1);
            if (predictor < 2) return data;
            int colors = Math.Max(1, doc.GetInt(parms, "Colors", 1));
            int bpc = Math.Max(1, doc.GetInt(parms, "BitsPerComponent", 8));
            int columns = Math.Max(1, doc.GetInt(parms, "Columns", 1));
            int bpp = Math.Max(1, colors * bpc / 8);
            int row = (colors * bpc * columns + 7) / 8;

            if (predictor == 2)
            {
                if (bpc != 8) return data;
                byte[] t = (byte[])data.Clone();
                for (int r = 0; r + row <= t.Length; r += row)
                    for (int i = bpp; i < row; i++) t[r + i] += t[r + i - bpp];
                return t;
            }

            int rows = (data.Length + row) / (row + 1);
            byte[] o = new byte[rows * row];
            for (int r = 0; r < rows; r++)
            {
                int src = r * (row + 1), dst = r * row, n = Math.Min(row, data.Length - src - 1);
                int type = data[src];
                for (int i = 0; i < n; i++)
                {
                    int left = i >= bpp ? o[dst + i - bpp] : 0;
                    int up = r > 0 ? o[dst + i - row] : 0;
                    int ul = r > 0 && i >= bpp ? o[dst + i - row - bpp] : 0;
                    int v = data[src + 1 + i];
                    switch (type)
                    {
                        case 1: v += left; break;
                        case 2: v += up; break;
                        case 3: v += (left + up) / 2; break;
                        case 4:
                            int p = left + up - ul, pa = Math.Abs(p - left), pb = Math.Abs(p - up), pc = Math.Abs(p - ul);
                            v += pa <= pb && pa <= pc ? left : pb <= pc ? up : ul;
                            break;
                    }
                    o[dst + i] = (byte)v;
                }
            }
            return o;
        }

        private static byte[] Lzw(byte[] data, bool early)
        {
            List<byte[]> table = new List<byte[]>(4096);
            for (int i = 0; i < 256; i++) table.Add(new[] { (byte)i });
            table.Add(null);
            table.Add(null);
            MemoryStream o = new MemoryStream();
            int bits = 0, nbits = 0, width = 9, shift = early ? 1 : 0;
            byte[] prev = null;
            foreach (byte b in data)
            {
                bits = (bits << 8) | b;
                nbits += 8;
                if (nbits < width) continue;
                int code = (bits >> (nbits - width)) & ((1 << width) - 1);
                nbits -= width;
                bits &= (1 << nbits) - 1;
                if (code == 257) break;
                if (code == 256)
                {
                    table.RemoveRange(258, table.Count - 258);
                    width = 9;
                    prev = null;
                    continue;
                }
                byte[] cur;
                if (code < table.Count) cur = table[code];
                else if (prev != null)
                {
                    cur = new byte[prev.Length + 1];
                    Buffer.BlockCopy(prev, 0, cur, 0, prev.Length);
                    cur[prev.Length] = prev[0];
                }
                else break;
                if (cur == null) break;
                o.Write(cur, 0, cur.Length);
                if (prev != null && table.Count < 4096)
                {
                    byte[] e = new byte[prev.Length + 1];
                    Buffer.BlockCopy(prev, 0, e, 0, prev.Length);
                    e[prev.Length] = cur[0];
                    table.Add(e);
                }
                prev = cur;
                int n = table.Count + shift;
                width = n >= 2048 ? 12 : n >= 1024 ? 11 : n >= 512 ? 10 : 9;
            }
            return o.ToArray();
        }

        private static byte[] AsciiHex(byte[] data)
        {
            MemoryStream o = new MemoryStream(data.Length / 2 + 1);
            int hi = -1;
            foreach (byte b in data)
            {
                if (b == '>') break;
                int v = PdfLexer.HexVal(b);
                if (v < 0) continue;
                if (hi < 0) hi = v;
                else
                {
                    o.WriteByte((byte)(hi * 16 + v));
                    hi = -1;
                }
            }
            if (hi >= 0) o.WriteByte((byte)(hi * 16));
            return o.ToArray();
        }

        private static byte[] Ascii85(byte[] data)
        {
            MemoryStream o = new MemoryStream(data.Length);
            uint acc = 0;
            int n = 0;
            foreach (byte b in data)
            {
                if (b == '~') break;
                if (PdfLexer.IsWhite(b)) continue;
                if (b == 'z' && n == 0)
                {
                    o.Write(new byte[4], 0, 4);
                    continue;
                }
                if (b < '!' || b > 'u') continue;
                acc = unchecked(acc * 85 + (uint)(b - '!'));
                if (++n == 5)
                {
                    for (int s = 24; s >= 0; s -= 8) o.WriteByte((byte)(acc >> s));
                    acc = 0;
                    n = 0;
                }
            }
            if (n > 1)
            {
                for (int i = n; i < 5; i++) acc = unchecked(acc * 85 + 84);
                for (int i = 0; i < n - 1; i++) o.WriteByte((byte)(acc >> (24 - 8 * i)));
            }
            return o.ToArray();
        }

        private static byte[] RunLength(byte[] data)
        {
            MemoryStream o = new MemoryStream(data.Length * 2);
            int p = 0;
            while (p < data.Length)
            {
                int n = data[p++];
                if (n == 128) break;
                if (n < 128)
                {
                    n = Math.Min(n + 1, data.Length - p);
                    o.Write(data, p, n);
                    p += n;
                }
                else if (p < data.Length)
                {
                    byte v = data[p++];
                    for (int i = 0; i < 257 - n; i++) o.WriteByte(v);
                }
            }
            return o.ToArray();
        }
    }
}
