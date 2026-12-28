using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using SuaPdf.Core;

namespace SuaPdf.Render
{
    /// <summary>Shows a picture of a document in other colours: all of them turned by the same angle around the colour wheel.</summary>
    public sealed class Recoloring
    {
        private const int RoughPixels = 1000000, StripPixels = 4000000, SmallPicture = 65536;
        private const long Quality = 92;

        private readonly PdfDocument doc;
        private readonly PdfStream bare;
        private readonly bool ownMask;
        private Size roughSize;
        private byte[] rough, roughMask;

        /// <summary>The picture with the colours that the document gave it.</summary>
        public readonly Picture Original;

        /// <summary>False when all of it is black, white and grey, which looks the same at every angle.</summary>
        public bool HasColor { get; private set; }

        public Recoloring(EditSession session, Picture picture)
        {
            doc = session.Doc;
            Original = picture.Original ?? picture;
            PdfDict d = Original.Main.Dict.Clone();
            // A mask that names colours, or colours that are mixed with one of their own, cannot be used for other colours.
            PdfStream soft = doc.Get(d, "SMask") as PdfStream;
            PdfArray matte = soft == null ? null : doc.GetArray(soft.Dict, "Matte");
            ownMask = (soft == null && doc.Get(d, "Mask") is PdfArray) || doc.GetInt(d, "SMaskInData", 0) != 0 || (matte != null && !Even(matte));
            foreach (string k in ownMask ? new[] { "OC" } : new[] { "OC", "SMask", "Mask" }) d[k] = null;
            bare = new PdfStream(d, Original.Main.Buf, Original.Main.Off, Original.Main.Len, Original.Main.CryptNum, Original.Main.CryptGen);
            HasColor = true;
        }

        private bool Even(PdfArray matte)
        {
            for (int i = 1; i < matte.Count; i++)
            {
                PdfNum a = doc.Resolve(matte[0]) as PdfNum, b = doc.Resolve(matte[i]) as PdfNum;
                if (a == null || b == null || Math.Abs(a.Value - b.Value) > 0.004) return false;
            }
            // In four printing colours even numbers are not grey.
            return matte.Count == 3 || matte.Count == 1;
        }

        /// <summary>With fewer pixels when there are many, to be shown at once while someone looks for the right angle.</summary>
        public Picture Rough(double angle)
        {
            if (rough == null)
            {
                double k = Math.Min(1, Math.Sqrt(RoughPixels / Math.Max(1.0, (double)Original.Width * Original.Height)));
                roughSize = new Size(Math.Max(1, (int)(Original.Width * k)), Math.Max(1, (int)(Original.Height * k)));
                byte[] all = new byte[3 * roughSize.Width * roughSize.Height], mask = ownMask ? new byte[roughSize.Width * roughSize.Height] : null;
                Read(roughSize, delegate(int y, byte[] rgb, byte[] alpha)
                {
                    Buffer.BlockCopy(rgb, 0, all, y * rgb.Length, rgb.Length);
                    if (mask != null) Buffer.BlockCopy(alpha, 0, mask, y * alpha.Length, alpha.Length);
                });
                rough = all;
                roughMask = mask;
                HasColor = Turn((byte[])all.Clone(), 0) > 12;
            }
            byte[] now = (byte[])rough.Clone();
            Turn(now, angle);
            PdfStream main = new PdfStream(Picture.Describe(roughSize.Width, roughSize.Height, new PdfName("DeviceRGB")), now);
            PdfStream soft = roughMask == null ? null : new PdfStream(Picture.Describe(roughSize.Width, roughSize.Height, new PdfName("DeviceGray")), roughMask);
            return Finish(angle, main, soft);
        }

        /// <summary>With every pixel, for the document.</summary>
        public Picture Fine(double angle)
        {
            if (Math.Abs(angle) < 0.05) return Original;
            int w = Original.Width, h = Original.Height;
            try
            {
                PixelPacker mask = ownMask ? new PixelPacker(1, w) : null;
                if (!IsPhoto())
                {
                    PixelPacker pack = new PixelPacker(3, w);
                    Read(new Size(w, h), delegate(int y, byte[] rgb, byte[] alpha)
                    {
                        Turn(rgb, angle);
                        pack.Add(rgb);
                        if (mask != null) mask.Add(alpha);
                    });
                    return Finish(angle, pack.Finish(), mask == null ? null : mask.Finish());
                }
                using (Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    BitmapData bits = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat);
                    try
                    {
                        Read(new Size(w, h), delegate(int y, byte[] rgb, byte[] alpha)
                        {
                            Turn(rgb, angle);
                            for (int i = 0; i < rgb.Length; i += 3)
                            {
                                byte t = rgb[i];
                                rgb[i] = rgb[i + 2];
                                rgb[i + 2] = t;
                            }
                            Marshal.Copy(rgb, 0, new IntPtr(bits.Scan0.ToInt64() + (long)y * bits.Stride), rgb.Length);
                            if (mask != null) mask.Add(alpha);
                        });
                    }
                    finally
                    {
                        b.UnlockBits(bits);
                    }
                    PdfDict d = Picture.Describe(w, h, new PdfName("DeviceRGB")).With("Filter", new PdfName("DCTDecode"));
                    return Finish(angle, new PdfStream(d, ToJpeg(b)), mask == null ? null : mask.Finish());
                }
            }
            catch (OutOfMemoryException)
            {
                throw new PdfException("Ảnh này quá lớn, máy không đủ bộ nhớ để đổi màu.");
            }
        }

        private Picture Finish(double angle, PdfStream main, PdfStream mask)
        {
            PdfDict d = Original.Main.Dict;
            return Picture.Recolored(Original, angle, main, mask, ownMask ? null : d["Mask"], ownMask ? null : d["SMask"]);
        }

        /// <summary>It was already stored with some loss, and would become many times larger without.</summary>
        private bool IsPhoto()
        {
            // JPEG blurs the borders between colours, which spoils small signs and logos most and saves next to nothing there.
            if ((long)Original.Width * Original.Height <= SmallPicture) return false;
            PdfObj f = doc.Get(Original.Main.Dict, "Filter");
            PdfArray a = f as PdfArray;
            PdfName n = (a == null ? f : a.Count == 0 ? null : doc.Resolve(a[a.Count - 1])) as PdfName;
            return n != null && (n.Value == "DCTDecode" || n.Value == "JPXDecode");
        }

        private static byte[] ToJpeg(Bitmap b)
        {
            using (EncoderParameters how = new EncoderParameters(1))
            using (how.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, Quality))
            {
                MemoryStream s = new MemoryStream();
                b.Save(s, Array.Find(ImageCodecInfo.GetImageEncoders(), delegate(ImageCodecInfo c) { return c.MimeType == "image/jpeg"; }), how);
                return s.ToArray();
            }
        }

        /// <summary>Hands over the picture row by row, in red, green and blue and with its opacity, the way it is drawn at a certain size.</summary>
        private void Read(Size size, Action<int, byte[], byte[]> row)
        {
            byte[] line = new byte[4 * size.Width], rgb = new byte[3 * size.Width], alpha = new byte[size.Width];
            using (PdfiumDocument d = new PdfiumDocument(PdfWriter.BuildPicture(doc, bare, size.Width, size.Height)))
            {
                int rows = Math.Max(1, StripPixels / size.Width);
                for (int top = 0; top < size.Height; top += rows)
                {
                    Rectangle part = new Rectangle(0, top, size.Width, Math.Min(rows, size.Height - top));
                    using (Bitmap b = d.Draw(0, size, part, ownMask))
                    {
                        BitmapData bits = b.LockBits(new Rectangle(Point.Empty, b.Size), ImageLockMode.ReadOnly, b.PixelFormat);
                        try
                        {
                            for (int y = 0; y < part.Height; y++)
                            {
                                Marshal.Copy(new IntPtr(bits.Scan0.ToInt64() + (long)y * bits.Stride), line, 0, line.Length);
                                for (int x = 0, i = 0, o = 0; x < size.Width; x++, i += 4)
                                {
                                    rgb[o++] = line[i + 2];
                                    rgb[o++] = line[i + 1];
                                    rgb[o++] = line[i];
                                    alpha[x] = line[i + 3];
                                }
                                row(top + y, rgb, alpha);
                            }
                        }
                        finally
                        {
                            b.UnlockBits(bits);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Turns colours by an angle and returns how far the most colourful one is from grey. The strongest and the weakest of
        /// red, green and blue stay as strong as they were; grey stays grey.
        /// </summary>
        public static int Turn(byte[] rgb, double angle)
        {
            // In tenths of a degree, 600 from one pure colour to the next.
            const int Step = 600;
            int by = (int)Math.Round(angle * 10) % (6 * Step), most = 0;
            if (by < 0) by += 6 * Step;
            for (int i = 0; i + 2 < rgb.Length; i += 3)
            {
                int r = rgb[i], g = rgb[i + 1], b = rgb[i + 2], hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b)), d = hi - lo;
                if (d == 0) continue;
                if (d > most) most = d;
                int side = Step * d, at = by * d + (hi == r ? (g - b) * Step : hi == g ? (b - r) * Step + 2 * side : (r - g) * Step + 4 * side);
                if (at < 0) at += 6 * side;
                else if (at >= 6 * side) at -= 6 * side;
                int part = at / side, step = (at - part * side + Step / 2) / Step, up = lo + step, down = hi - step;
                rgb[i] = (byte)(part == 0 || part == 5 ? hi : part == 1 ? down : part == 4 ? up : lo);
                rgb[i + 1] = (byte)(part == 1 || part == 2 ? hi : part == 0 ? up : part == 3 ? down : lo);
                rgb[i + 2] = (byte)(part == 3 || part == 4 ? hi : part == 2 ? up : part == 5 ? down : lo);
            }
            return most;
        }

        /// <summary>The same for one colour, 0xRRGGBB.</summary>
        public static int Turn(int color, double angle)
        {
            byte[] c = { (byte)(color >> 16), (byte)(color >> 8), (byte)color };
            Turn(c, angle);
            return c[0] << 16 | c[1] << 8 | c[2];
        }
    }
}
