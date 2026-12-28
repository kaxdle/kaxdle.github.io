using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SuaPdf.Core;

namespace SuaPdf.Render
{
    /// <summary>Reads a picture file that someone chose.</summary>
    public static class PictureFile
    {
        /// <summary>For the window that asks for a file.</summary>
        public const string Kinds = "*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff";

        private const int OrientationTag = 0x112;

        /// <exception cref="PdfException">The file is not a picture that this program can read.</exception>
        public static Picture Read(byte[] file)
        {
            Picture p = Picture.FromJpeg(file);
            if (p != null) return p;
            try
            {
                using (Bitmap b = new Bitmap(new MemoryStream(file), true)) return Take(b, file);
            }
            catch (ArgumentException)
            {
                throw new PdfException(Why(file));
            }
            catch (ExternalException)
            {
                throw new PdfException(Why(file));
            }
            catch (OutOfMemoryException)
            {
                throw new PdfException("Ảnh này quá lớn hoặc bị hỏng nên không đọc được.");
            }
        }

        private static string Why(byte[] b)
        {
            string start = Encoding.ASCII.GetString(b, 0, Math.Min(12, b.Length));
            string kind = start.StartsWith("RIFF") && start.EndsWith("WEBP") ? "WebP" : start.Length == 12 && start.Substring(4, 4) == "ftyp" ? "HEIC hoặc AVIF" : null;
            return (kind == null ? "Không đọc được file này như một tấm ảnh." : "Đây là ảnh " + kind + ", chương trình chưa đọc được.") + " Hãy dùng ảnh JPG, PNG, BMP, GIF hoặc TIFF"
                + (kind == null ? "." : ": mở ảnh bằng Paint rồi lưu thành PNG.");
        }

        private static Picture Take(Bitmap b, byte[] file)
        {
            int w = b.Width, h = b.Height;
            bool gray = true, solid = true;
            // Once to see what the picture needs, once to pack it.
            Rows(b, delegate(byte[] line)
            {
                for (int i = 0; i < line.Length; i += 4)
                {
                    solid &= line[i + 3] == 255;
                    gray &= line[i + 3] == 0 || (line[i] == line[i + 1] && line[i] == line[i + 2]);
                }
            });
            int colors = gray ? 1 : 3;
            PixelPacker pack = new PixelPacker(colors, w), mask = solid ? null : new PixelPacker(1, w);
            byte[] row = new byte[colors * w], alpha = new byte[w];
            Rows(b, delegate(byte[] line)
            {
                for (int x = 0, i = 0, o = 0; x < w; x++, i += 4)
                {
                    // Nobody sees the colour of what is not there, but it can make the file larger.
                    bool none = line[i + 3] == 0;
                    row[o++] = none ? (byte)255 : line[i + 2];
                    if (!gray)
                    {
                        row[o++] = none ? (byte)255 : line[i + 1];
                        row[o++] = none ? (byte)255 : line[i];
                    }
                    alpha[x] = line[i + 3];
                }
                pack.Add(row);
                if (mask != null) mask.Add(alpha);
            });
            return Picture.FromPixels(pack, mask, Orientation(b), file);
        }

        private static void Rows(Bitmap b, Action<byte[]> row)
        {
            byte[] line = new byte[4 * b.Width];
            BitmapData bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < b.Height; y++)
                {
                    Marshal.Copy(new IntPtr(bits.Scan0.ToInt64() + (long)y * bits.Stride), line, 0, line.Length);
                    row(line);
                }
            }
            finally
            {
                b.UnlockBits(bits);
            }
        }

        private static int Orientation(Bitmap b)
        {
            if (Array.IndexOf(b.PropertyIdList, OrientationTag) < 0) return 1;
            byte[] v = b.GetPropertyItem(OrientationTag).Value;
            int n = v == null || v.Length < 2 ? 1 : BitConverter.ToUInt16(v, 0);
            return n >= 1 && n <= 8 ? n : 1;
        }
    }
}
