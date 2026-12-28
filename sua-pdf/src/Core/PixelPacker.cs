using System;
using System.IO;
using System.IO.Compression;

namespace SuaPdf.Core
{
    /// <summary>Compresses the rows of a picture without loss, the way PNG files do. Eight bits for every colour.</summary>
    public sealed class PixelPacker
    {
        private static readonly int[] Kinds = { 0, 1, 2, 4 };

        private readonly int colors, columns;
        private readonly byte[][] tries = new byte[Kinds.Length][];
        private readonly MemoryStream output = new MemoryStream();
        private readonly DeflateStream zip;
        private byte[] above;
        private uint a = 1, b;
        private int rows;

        public PixelPacker(int colors, int columns)
        {
            this.colors = colors;
            this.columns = columns;
            for (int i = 0; i < Kinds.Length; i++) tries[i] = new byte[1 + colors * columns];
            above = new byte[colors * columns];
            output.WriteByte(0x78);
            output.WriteByte(0x9C);
            zip = new DeflateStream(output, CompressionLevel.Optimal, true);
        }

        public void Add(byte[] row)
        {
            byte[] best = null;
            int least = int.MaxValue;
            for (int k = 0; k < Kinds.Length; k++)
            {
                // Rows of small numbers pack best.
                int sum = Difference(Kinds[k], row, tries[k]);
                if (sum >= least) continue;
                least = sum;
                best = tries[k];
            }
            zip.Write(best, 0, best.Length);
            for (int i = 0; i < best.Length;)
            {
                for (int end = Math.Min(best.Length, i + 3800); i < end; i++)
                {
                    a += best[i];
                    b += a;
                }
                a %= 65521;
                b %= 65521;
            }
            Buffer.BlockCopy(row, 0, above, 0, above.Length);
            rows++;
        }

        private int Difference(int kind, byte[] row, byte[] o)
        {
            int sum = 0, n = above.Length, c = colors;
            byte[] up = above;
            o[0] = (byte)kind;
            for (int i = 0; i < n; i++)
            {
                int left = i >= c ? row[i - c] : 0, guess = 0;
                if (kind == 1) guess = left;
                else if (kind == 2) guess = up[i];
                else if (kind == 4)
                {
                    int corner = i >= c ? up[i - c] : 0, l = Math.Abs(up[i] - corner), u = Math.Abs(left - corner), d = Math.Abs(left + up[i] - 2 * corner);
                    guess = l <= u && l <= d ? left : u <= d ? up[i] : corner;
                }
                byte v = (byte)(row[i] - guess);
                o[i + 1] = v;
                sum += v < 128 ? v : 256 - v;
            }
            return sum;
        }

        /// <summary>The finished picture, grey or in red, green and blue.</summary>
        internal PdfStream Finish()
        {
            zip.Dispose();
            foreach (uint v in new[] { b >> 8, b & 255, a >> 8, a & 255 }) output.WriteByte((byte)v);
            PdfDict how = new PdfDict().With("Predictor", new PdfNum(15)).With("Colors", new PdfNum(colors)).With("Columns", new PdfNum(columns));
            return new PdfStream(Picture.Describe(columns, rows, new PdfName(colors == 1 ? "DeviceGray" : "DeviceRGB")).With("Filter", new PdfName("FlateDecode")).With("DecodeParms", how), output.ToArray());
        }
    }
}
