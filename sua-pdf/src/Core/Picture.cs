using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SuaPdf.Core
{
    /// <summary>A picture that can take the place of another one. However often it is used, the file holds it once.</summary>
    public sealed class Picture
    {
        /// <summary>One object of the file. A picture that is part of a layer needs one of its own for that layer.</summary>
        internal sealed class Copy
        {
            public PdfObj Layer;
            public int Num;
            public PdfStream Stream;
        }

        /// <summary>Size in pixels, the way the picture is stored.</summary>
        public readonly int Width, Height;

        /// <summary>How it has to be turned to be upright, in the numbers that cameras use; 1 is not at all.</summary>
        internal readonly int Turn = 1;

        /// <summary>The picture that this one shows in other colours, and how far they are turned around the colour wheel.</summary>
        public readonly Picture Original;
        public readonly double Angle;

        /// <summary>The picture without its mask, which says where it is transparent.</summary>
        internal readonly PdfStream Main;

        /// <summary>Where it is transparent, unless <see cref="Main"/> says that itself.</summary>
        internal readonly PdfStream Mask;
        private readonly PdfStream profile;
        private int maskNum, profileNum;

        /// <summary>The object that the file itself has for this picture; null for one that was added.</summary>
        internal readonly PdfRef There;
        internal readonly List<Copy> Copies = new List<Copy>();

        /// <summary>The contents of the file that it came from, in short.</summary>
        internal string Print;

        private Picture(PdfStream main, PdfStream mask, byte[] profile, int components, int turn, Picture original, double angle)
        {
            Main = main;
            Mask = mask;
            PdfNum w = main.Dict["Width"] as PdfNum, h = main.Dict["Height"] as PdfNum;
            Width = w == null ? 0 : w.Int;
            Height = h == null ? 0 : h.Int;
            Turn = turn;
            Original = original;
            Angle = angle;
            if (profile == null) return;
            string plain = components == 1 ? "DeviceGray" : components == 3 ? "DeviceRGB" : "DeviceCMYK";
            this.profile = new PdfStream(new PdfDict().With("N", new PdfNum(components)).With("Alternate", new PdfName(plain)), profile);
        }

        /// <summary>One that the file has already.</summary>
        internal Picture(PdfStream there, PdfRef num, int width, int height)
        {
            Main = there;
            There = num;
            Width = width;
            Height = height;
        }

        /// <summary>A JPEG file as it is, without any loss; null when it is something else or too unusual for that.</summary>
        public static Picture FromJpeg(byte[] file)
        {
            Jpeg j = Jpeg.Read(file);
            if (j == null) return null;
            PdfDict d = Describe(j.Width, j.Height, new PdfName(j.Components == 1 ? "DeviceGray" : j.Components == 3 ? "DeviceRGB" : "DeviceCMYK")).With("Filter", new PdfName("DCTDecode"));
            if (j.Components == 4 && j.Adobe) d["Decode"] = PdfArray.Of(1, 0, 1, 0, 1, 0, 1, 0);
            return new Picture(new PdfStream(d, j.Data), null, j.Profile, j.Components, j.Turn, null, 0) { Print = Sum(file) };
        }

        /// <param name="mask">Where the picture is transparent; null when it is not.</param>
        public static Picture FromPixels(PixelPacker colors, PixelPacker mask, int turn, byte[] file)
        {
            return new Picture(colors.Finish(), mask == null ? null : mask.Finish(), null, 0, turn, null, 0) { Print = Sum(file) };
        }

        /// <summary>The same picture in other colours; what was transparent stays so.</summary>
        internal static Picture Recolored(Picture original, double angle, PdfStream main, PdfStream mask, PdfObj oldMask, PdfObj oldSoft)
        {
            if (oldMask != null) main.Dict["Mask"] = oldMask;
            if (oldSoft != null) main.Dict["SMask"] = oldSoft;
            return new Picture(main, mask, null, 0, original.Turn, original, angle);
        }

        internal static PdfDict Describe(int width, int height, PdfObj space)
        {
            return new PdfDict().With("Type", new PdfName("XObject")).With("Subtype", new PdfName("Image")).With("Width", new PdfNum(width)).With("Height", new PdfNum(height))
                .With("ColorSpace", space).With("BitsPerComponent", new PdfNum(8));
        }

        /// <summary>Tells files apart; there is nothing to protect here.</summary>
        internal static string Sum(byte[] file)
        {
            uint a = 2166136261, b = 5381;
            foreach (byte x in file)
            {
                a = unchecked((a ^ x) * 16777619);
                b = unchecked(b * 33 + x);
            }
            return file.Length + "-" + a + "-" + b;
        }

        /// <summary>Width divided by height once it is upright.</summary>
        internal double Shape { get { return Turn > 4 ? Height / (double)Width : Width / (double)Height; } }

        /// <summary>From the picture as it is stored to the picture as it should be seen, both in the unit square.</summary>
        internal Matrix Upright
        {
            get
            {
                switch (Turn)
                {
                    case 2: return new Matrix(-1, 0, 0, 1, 1, 0);
                    case 3: return new Matrix(-1, 0, 0, -1, 1, 1);
                    case 4: return new Matrix(1, 0, 0, -1, 0, 1);
                    case 5: return new Matrix(0, -1, -1, 0, 1, 1);
                    case 6: return new Matrix(0, -1, 1, 0, 0, 1);
                    case 7: return new Matrix(0, 1, 1, 0, 0, 0);
                    case 8: return new Matrix(0, 1, -1, 0, 1, 0);
                }
                return Matrix.Identity;
            }
        }

        /// <summary>
        /// Where it goes when it takes the place of something: upright for whoever reads the page, in the middle, and as
        /// large as it can be without being distorted.
        /// </summary>
        /// <param name="page">By how much the page is turned.</param>
        /// <param name="fill">Leave nothing of the place empty; what sticks out is cropped.</param>
        internal Matrix Into(Quad place, int page, bool fill)
        {
            double turn = page * Math.PI / 180, most = -2;
            PointD right = new PointD(Math.Cos(turn), Math.Sin(turn)), u = new PointD(), v = u, c = place.Center;
            for (int i = 0; i < 4; i++)
            {
                PointD a = place[(i + 1) % 4] - place[i];
                double along = a.Dot(right) / Math.Max(1e-12, a.Length);
                if (along <= most + 1e-9) continue;
                most = along;
                u = a;
                v = place[(i + 3) % 4] - place[i];
            }
            double k = Shape * v.Length / Math.Max(1e-12, u.Length);
            // Hardly any difference: nobody sees the distortion, but everybody a thin gap.
            if (Math.Abs(k - 1) > 0.02)
            {
                if ((k < 1) != fill) u = u * k;
                else v = v * (1 / k);
            }
            PointD o = c - (u + v) * 0.5;
            return Upright * new Matrix(u.X, u.Y, v.X, v.Y, o.X, o.Y);
        }

        /// <summary>Reference to it, together with all objects that the document does not have (any more).</summary>
        internal PdfRef Put(PdfDocument doc, PdfObj layer, Dictionary<int, PdfObj> added)
        {
            if (There != null) return There;
            PdfRef r = layer as PdfRef;
            Copy c = Copies.Find(delegate(Copy x)
            {
                PdfRef o = x.Layer as PdfRef;
                return x.Layer == layer || (o != null && r != null && o.Num == r.Num);
            });
            if (c == null)
            {
                PdfDict d = Main.Dict.Clone();
                if (Mask != null)
                {
                    if (maskNum == 0) maskNum = doc.NewNum();
                    d["SMask"] = new PdfRef(maskNum, 0);
                }
                if (profile != null)
                {
                    if (profileNum == 0) profileNum = doc.NewNum();
                    d["ColorSpace"] = new PdfArray(new PdfObj[] { new PdfName("ICCBased"), new PdfRef(profileNum, 0) });
                }
                if (layer != null) d["OC"] = layer;
                Copies.Add(c = new Copy { Layer = layer, Num = doc.NewNum(), Stream = new PdfStream(d, Main.Buf, Main.Off, Main.Len, 0, 0) });
            }
            // Undo takes the objects out of the document again.
            if (doc.GetObj(c.Num) != c.Stream) added[c.Num] = c.Stream;
            if (Mask != null && doc.GetObj(maskNum) != Mask) added[maskNum] = Mask;
            if (profile != null && doc.GetObj(profileNum) != profile) added[profileNum] = profile;
            return new PdfRef(c.Num, 0);
        }
    }

    /// <summary>Knows what the pictures of a document are, beyond what the file says: which of them are the same one in other colours.</summary>
    public sealed class Pictures
    {
        private readonly PdfDocument doc;
        private readonly List<Picture> files = new List<Picture>();

        /// <summary>Forgets pictures that are neither in the document nor in its history any more.</summary>
        private readonly ConditionalWeakTable<PdfStream, Picture> known = new ConditionalWeakTable<PdfStream, Picture>();

        internal Pictures(PdfDocument doc) { this.doc = doc; }

        /// <summary>The picture that a shape shows.</summary>
        public Picture Of(ShapeItem s)
        {
            Picture p;
            if (s.Image == null) return null;
            if (known.TryGetValue(s.Image, out p)) return p;
            p = s.Inline ? new Picture(Spelled(s), null, s.PixelWidth, s.PixelHeight) : new Picture(s.Image, s.Ref as PdfRef, s.PixelWidth, s.PixelHeight);
            known.Add(s.Image, p);
            return p;
        }

        /// <summary>The picture of a file, the very same one when that file was used before.</summary>
        public Picture Seen(byte[] file)
        {
            string print = Picture.Sum(file);
            return files.Find(delegate(Picture p) { return p.Print == print; });
        }

        internal PdfRef Put(Picture p, PdfObj layer, Dictionary<int, PdfObj> added)
        {
            PdfRef r = p.Put(doc, layer, added);
            foreach (Picture.Copy c in p.Copies)
            {
                Picture o;
                if (!known.TryGetValue(c.Stream, out o)) known.Add(c.Stream, p);
            }
            if (p.Print != null && !files.Contains(p)) files.Add(p);
            return r;
        }

        /// <summary>A picture that is written into the content, as an object of its own: without short names, and without names that only the page knows.</summary>
        private PdfStream Spelled(ShapeItem s)
        {
            PdfDict d = new PdfDict().With("Type", new PdfName("XObject")).With("Subtype", new PdfName("Image"));
            foreach (KeyValuePair<string, PdfObj> kv in s.Image.Dict.Map)
            {
                string key = Long(kv.Key, "BPC", "BitsPerComponent", "CS", "ColorSpace", "D", "Decode", "DP", "DecodeParms", "F", "Filter", "H", "Height", "IM", "ImageMask", "I", "Interpolate", "W", "Width");
                PdfObj v = kv.Value;
                if (key == "Filter") v = Each(v, delegate(string n) { return Long(n, "AHx", "ASCIIHexDecode", "A85", "ASCII85Decode", "LZW", "LZWDecode", "Fl", "FlateDecode", "RL", "RunLengthDecode", "CCF", "CCITTFaxDecode", "DCT", "DCTDecode"); });
                if (key == "ColorSpace")
                {
                    PdfName named = v as PdfName;
                    PdfDict all = named == null ? null : doc.GetDict(s.Container.Resources, "ColorSpace");
                    v = (all == null ? null : all[named.Value]) ?? Each(v, delegate(string n) { return Long(n, "G", "DeviceGray", "RGB", "DeviceRGB", "CMYK", "DeviceCMYK", "I", "Indexed"); });
                }
                d[key] = v;
            }
            return new PdfStream(d, s.Image.Buf, s.Image.Off, s.Image.Len, 0, 0);
        }

        private static string Long(string name, params string[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2)
                if (pairs[i] == name) return pairs[i + 1];
            return name;
        }

        private static PdfObj Each(PdfObj v, Func<string, string> spell)
        {
            PdfName n = v as PdfName;
            if (n != null) return new PdfName(spell(n.Value));
            PdfArray a = v as PdfArray;
            if (a == null) return v;
            PdfArray r = new PdfArray();
            foreach (PdfObj o in a.Items) r.Items.Add(o is PdfName ? new PdfName(spell(((PdfName)o).Value)) : o);
            return r;
        }

        /// <summary>False for pictures that cannot have any colour, such as black and white scans.</summary>
        public bool MayHaveColor(ShapeItem s)
        {
            if (s.Stencil || s.Image == null) return false;
            Picture p = Of(s);
            return !IsGray((p.Original ?? p).Main.Dict["ColorSpace"], 0);
        }

        private bool IsGray(PdfObj space, int depth)
        {
            space = doc.Resolve(space);
            PdfArray a = space as PdfArray;
            PdfName n = (a == null ? space : doc.Resolve(a[0])) as PdfName;
            if (n == null || depth > 4) return false;
            if (n.Value == "DeviceGray" || n.Value == "CalGray") return true;
            if (a == null) return false;
            PdfStream icc = doc.Resolve(a[1]) as PdfStream;
            if (n.Value == "ICCBased") return icc != null && doc.GetInt(icc.Dict, "N", 0) == 1;
            return n.Value == "Indexed" && IsGray(a[1], depth + 1);
        }
    }
}
