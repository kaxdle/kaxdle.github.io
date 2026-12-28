using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>
    /// A JPEG file that a PDF can hold as it is, without losing any quality. What the camera wrote about the picture,
    /// such as the place where it was taken, is left out.
    /// </summary>
    internal sealed class Jpeg
    {
        private const int MaxProfile = 4 << 20;

        public int Width, Height, Components, Turn = 1;

        /// <summary>Written by Adobe software, which stores the four printing colours upside down.</summary>
        public bool Adobe;

        /// <summary>The exact meaning of the colours, when the file tells it.</summary>
        public byte[] Profile;
        public byte[] Data;

        /// <summary>Null when this is no JPEG, or one of the rare kinds that viewers cannot show.</summary>
        public static Jpeg Read(byte[] b)
        {
            if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
            Jpeg j = new Jpeg();
            SortedDictionary<int, byte[]> profile = new SortedDictionary<int, byte[]>();
            MemoryStream o = new MemoryStream(b.Length);
            o.Write(b, 0, 2);
            int p = 2;
            bool scanned = false, ended = false;
            while (p + 4 <= b.Length)
            {
                if (b[p] != 0xFF) return null;
                int m = b[p + 1];
                if (m == 0xFF)
                {
                    p++;
                    continue;
                }
                if (m == 0xD9)
                {
                    ended = true;
                    break;
                }
                int len = b[p + 2] << 8 | b[p + 3], next = p + 2 + len;
                if (len < 2 || next > b.Length) break;
                bool keep = true;
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    // Baseline, extended and progressive; the others exist only on paper.
                    if (m > 0xC2 || len < 8 || b[p + 4] != 8) return null;
                    j.Height = b[p + 5] << 8 | b[p + 6];
                    j.Width = b[p + 7] << 8 | b[p + 8];
                    j.Components = b[p + 9];
                }
                else if (m == 0xE0) keep = Starts(b, p + 4, next, "JFIF\0");
                else if (m == 0xEE) keep = j.Adobe = Starts(b, p + 4, next, "Adobe");
                else if (m >= 0xE1 && m <= 0xEF || m == 0xFE)
                {
                    keep = false;
                    if (m == 0xE1 && Starts(b, p + 4, next, "Exif\0\0")) j.Turn = Orientation(b, p + 10, next);
                    if (m == 0xE2 && Starts(b, p + 4, next, "ICC_PROFILE\0") && next > p + 18) profile[b[p + 16]] = Part(b, p + 18, next);
                }
                if (keep) o.Write(b, p, next - p);
                p = next;
                if (m != 0xDA) continue;
                // The picture itself goes on until the next real marker.
                while (p + 1 < b.Length && !(b[p] == 0xFF && b[p + 1] != 0 && (b[p + 1] < 0xD0 || b[p + 1] > 0xD7))) p++;
                if (p + 1 >= b.Length) p = b.Length;
                o.Write(b, next, p - next);
                scanned = true;
            }
            // A file that was cut off shows as much as there is of it.
            if (!scanned || j.Width == 0 || j.Height == 0 || (j.Components != 1 && j.Components != 3 && j.Components != 4)) return null;
            if (!ended && p < b.Length && b.Length - p > 4) return null;
            o.WriteByte(0xFF);
            o.WriteByte(0xD9);
            j.Data = o.ToArray();
            j.Profile = Joined(profile, j.Components);
            return j;
        }

        private static bool Starts(byte[] b, int at, int end, string with)
        {
            if (at + with.Length > end) return false;
            for (int i = 0; i < with.Length; i++)
                if (b[at + i] != with[i]) return false;
            return true;
        }

        private static byte[] Part(byte[] b, int from, int to)
        {
            byte[] r = new byte[to - from];
            Buffer.BlockCopy(b, from, r, 0, r.Length);
            return r;
        }

        /// <summary>The colour profile, unless it is damaged or belongs to another kind of colours.</summary>
        private static byte[] Joined(SortedDictionary<int, byte[]> parts, int components)
        {
            MemoryStream all = new MemoryStream();
            int expected = 1;
            foreach (KeyValuePair<int, byte[]> kv in parts)
            {
                if (kv.Key != expected++) return null;
                all.Write(kv.Value, 0, kv.Value.Length);
            }
            byte[] p = all.ToArray();
            if (p.Length < 128 || p.Length > MaxProfile || Encoding.ASCII.GetString(p, 36, 4) != "acsp" || p[8] > 4) return null;
            int size = p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3];
            string space = Encoding.ASCII.GetString(p, 16, 4);
            return size == p.Length && space == (components == 1 ? "GRAY" : components == 3 ? "RGB " : "CMYK") ? p : null;
        }

        /// <summary>How the camera was held.</summary>
        private static int Orientation(byte[] b, int from, int to)
        {
            if (to - from < 14) return 1;
            bool little = b[from] == 'I';
            long at = from + Int(b, from + 4, 4, little);
            if (at + 2 > to || at < from) return 1;
            int n = (int)Int(b, (int)at, 2, little);
            for (int i = 0; i < n; i++)
            {
                int e = (int)at + 2 + 12 * i;
                if (e + 12 > to) break;
                if (Int(b, e, 2, little) != 0x112) continue;
                int v = (int)Int(b, e + 8, 2, little);
                return v >= 1 && v <= 8 ? v : 1;
            }
            return 1;
        }

        private static long Int(byte[] b, int at, int bytes, bool little)
        {
            long v = 0;
            for (int i = 0; i < bytes; i++) v = v << 8 | b[little ? at + bytes - 1 - i : at + i];
            return v;
        }
    }
}
