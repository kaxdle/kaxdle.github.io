using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using SuaPdf.Core;
using SuaPdf.Render;

namespace SuaPdf.Tests
{
    /// <summary>Other pictures and other colours in place of those that a file has: nothing else may change.</summary>
    internal static class PictureChecks
    {
        private const int Most = 12000000;
        private static int bad, checks;

        private static void Expect(bool ok, string what, params object[] args)
        {
            checks++;
            if (ok) return;
            bad++;
            if (bad < 20) Console.WriteLine(what, args);
        }

        public static int Run(string file, int most, int perPage)
        {
            string password = Environment.GetEnvironmentVariable("PASSWORD");
            byte[] data = File.ReadAllBytes(file);
            EditSession s = new EditSession(file, data, string.IsNullOrEmpty(password) ? null : password, null);
            Wheel();
            byte[][] files = { Sheet(ImageFormat.Png, true), Turned(Sheet(ImageFormat.Jpeg, false), 6) };
            int pictures = 0;
            for (int p = 0; p < s.PageCount && p < most; p++)
            {
                List<int> all = new List<int>();
                PageModel m = s.Model(p);
                for (int i = 0; i < m.Shapes.Count; i++)
                    if (m.Shapes[i].Kind == ShapeKind.Image && !m.Shapes[i].Hidden && !m.Shapes[i].Body.IsEmpty) all.Add(i);
                int step = Math.Max(1, all.Count / perPage);
                for (int i = 0; i < all.Count; i += step)
                {
                    pictures++;
                    ShapeItem x = s.Model(p).Shapes[all[i]];
                    string name = "page " + (p + 1) + " picture " + i + " (" + x.PixelWidth + "x" + x.PixelHeight + " " + x.Container.Path + ")";
                    if (s.Pictures.MayHaveColor(x) && (long)x.PixelWidth * x.PixelHeight < Most) Recolor(s, p, all[i], name);
                    for (int f = 0; f < files.Length; f++) Replace(s, p, all[i], files[f], f == 1 ? 6 : 1, name + (f == 0 ? " png" : " jpeg"));
                    Expect(!s.Doc.IsModified && !s.IsDirty, "{0}: undo leaves something behind", name);
                }
            }
            if (pictures > 0) Everywhere(s, files[0]);
            Console.WriteLine("{0}: {1} checks, {2} problems, {3} pictures", Path.GetFileName(file), checks, bad, pictures);
            return bad == 0 ? 0 : 1;
        }

        /// <summary>The colour wheel itself.</summary>
        private static void Wheel()
        {
            Random r = new Random(3);
            for (int i = 0; i < 3000; i++)
            {
                byte[] c = { (byte)r.Next(256), (byte)r.Next(256), (byte)r.Next(256) }, d = (byte[])c.Clone();
                Recoloring.Turn(d, 120);
                Expect(d[0] == c[2] && d[1] == c[0] && d[2] == c[1], "120 degrees do not exchange the colours of {0} {1} {2}", c[0], c[1], c[2]);
                Recoloring.Turn(d, -120);
                Expect(d[0] == c[0] && d[1] == c[1] && d[2] == c[2], "120 degrees and back is not the same");
                double a = r.Next(-1800, 1800) / 10.0;
                Recoloring.Turn(d, a);
                Expect(Math.Max(d[0], Math.Max(d[1], d[2])) == Math.Max(c[0], Math.Max(c[1], c[2])) && Math.Min(d[0], Math.Min(d[1], d[2])) == Math.Min(c[0], Math.Min(c[1], c[2])), "{0} degrees change more than the colour", a);
                Recoloring.Turn(d, -a);
                Expect(Math.Abs(d[0] - c[0]) < 3 && Math.Abs(d[1] - c[1]) < 3 && Math.Abs(d[2] - c[2]) < 3, "{0} degrees and back is not the same", a);
            }
            Expect(Recoloring.Turn(0xFF0000, 60) == 0xFFFF00 && Recoloring.Turn(0xFF0000, 180) == 0x00FFFF && Recoloring.Turn(0x808080, 77) == 0x808080, "the colour wheel turns the wrong way");
        }

        /// <summary>A picture of 60 x 40 pixels, with a corner that marks which side is up.</summary>
        private static byte[] Sheet(ImageFormat format, bool holes)
        {
            using (Bitmap b = new Bitmap(60, 40, PixelFormat.Format32bppArgb))
            {
                for (int y = 0; y < 40; y++)
                    for (int x = 0; x < 60; x++) b.SetPixel(x, y, x < 20 && y < 10 ? Color.Red : holes && x > 30 && y > 20 ? Color.FromArgb(0, 9, 9, 9) : Color.FromArgb(holes && x > 30 ? 128 : 255, 20, 4 * x, 160));
                MemoryStream m = new MemoryStream();
                b.Save(m, format);
                return m.ToArray();
            }
        }

        /// <summary>The same JPEG file as if the camera had been held differently.</summary>
        private static byte[] Turned(byte[] jpeg, int how)
        {
            byte[] exif = { 0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)how, 0, 0, 0, 0, 0, 0 };
            byte[] r = new byte[jpeg.Length + exif.Length];
            Buffer.BlockCopy(jpeg, 0, r, 0, 2);
            Buffer.BlockCopy(exif, 0, r, 2, exif.Length);
            Buffer.BlockCopy(jpeg, 2, r, 2 + exif.Length, jpeg.Length - 2);
            return r;
        }

        /// <summary>A picture on white, where hiding a part of it looks the same before and after its colours are turned.</summary>
        private static byte[] Alone(PdfDocument doc, Picture p)
        {
            Size size = new Size(p.Width, p.Height);
            PdfStream shown = new PdfStream(p.Main.Dict.Clone().With("OC", null), p.Main.Buf, p.Main.Off, p.Main.Len, p.Main.CryptNum, p.Main.CryptGen);
            using (PdfiumDocument x = new PdfiumDocument(PdfWriter.BuildPicture(doc, shown, size.Width, size.Height, p.Mask)))
            using (Bitmap b = x.Draw(0, size, new Rectangle(Point.Empty, size), false)) return Checks.Bytes(b);
        }

        private static byte[] Page(EditSession s, int page)
        {
            using (Bitmap b = Checks.Draw(s.Doc, s.Doc.Pages[page])) return Checks.Bytes(b);
        }

        private static void Recolor(EditSession s, int page, int at, string name)
        {
            PageModel m = s.Model(page);
            ShapeItem x = m.Shapes[at];
            Picture there = s.Pictures.Of(x);
            byte[] before = Page(s, page);
            Recoloring r = new Recoloring(s, there);
            Expect(r.Original == there && r.Fine(0) == there, "{0}: no angle is not the picture itself", name);

            // All the way round: the same colours, but written anew, with the masks of the old picture.
            Picture round = r.Fine(360);
            EditResult done = s.Do(m, "màu", delegate(PageEditor e) { e.ChangeShape(x, new LineChange { Picture = round, SamePlace = true }); });
            double off = Checks.Difference(before, Page(s, page));
            Expect(off < 0.5, "{0}: writing it anew changes {1:0.00}% of the page", name, off);
            ShapeItem now = done.FindShape(s.Model(page));
            Expect(now != null && now.Kind == ShapeKind.Image && Same(now.Quad, x.Quad, 0.01) && Same(now.Bounds, x.Bounds), "{0}: it moved", name);
            if (now != null)
            {
                Expect(s.Pictures.Of(now) == round && s.Pictures.Of(now).Original == there, "{0}: it is not known again", name);
                // From there back to the original.
                EditResult back = s.Do(s.Model(page), "màu", delegate(PageEditor e) { e.ChangeShape(now, new LineChange { Picture = there, SamePlace = true }); });
                ShapeItem old = back.FindShape(s.Model(page));
                Expect(old != null && s.Pictures.Of(old).Original == null && Checks.Difference(before, Page(s, page)) < 0.001, "{0}: the original does not come back", name);
                s.Undo();
            }
            s.Undo();
            m = s.Model(page);
            x = m.Shapes[at];

            // A third of the way: every pixel has the colour that belongs there.
            byte[] a = Alone(s.Doc, there), b = Alone(s.Doc, r.Fine(120));
            long sum = 0;
            for (int i = 0; i + 3 < a.Length; i += 4) sum += Math.Abs(a[i] - b[i + 2]) + Math.Abs(a[i + 1] - b[i]) + Math.Abs(a[i + 2] - b[i + 1]);
            double mean = sum / (a.Length * 0.75);
            Expect(mean < 8, "{0}: the colours are off by {1:0.0}", name, mean);
            Picture rough = r.Rough(-75);
            Expect(rough.Original == there && rough.Width * rough.Height <= 1000001 && Math.Abs(rough.Width / (double)rough.Height / (there.Width / (double)there.Height) - 1) < 0.1 + 2.0 / Math.Min(rough.Width, rough.Height), "{0}: the rough picture is {1}x{2}", name, rough.Width, rough.Height);
            s.Preview(m, delegate(PageEditor e) { e.ChangeShape(x, new LineChange { Picture = rough, SamePlace = true }); });
            byte[] quick = Page(s, page);
            s.Drop();
            Picture fine = r.Fine(-75);
            s.Preview(m, delegate(PageEditor e) { e.ChangeShape(x, new LineChange { Picture = fine, SamePlace = true }); });
            off = Checks.Difference(quick, Page(s, page));
            s.Drop();
            // Lines of one pixel look different in fewer pixels.
            Expect(off < 6, "{0}: the preview differs from the result in {1:0.00}% of the page", name, off);
        }

        private static void Replace(EditSession s, int page, int at, byte[] file, int turn, string name)
        {
            PageModel m = s.Model(page);
            ShapeItem x = m.Shapes[at];
            Picture p = s.Pictures.Seen(file) ?? PictureFile.Read(file);
            int shown = Shown(s, x);
            Dictionary<string, int> others = ShapeChecks.Inventory(m, x, false);
            EditResult done = s.Do(m, "ảnh", delegate(PageEditor e) { e.ChangeShape(x, new LineChange { Picture = p }); });
            PageModel after = s.Model(page);
            int more;
            string lost = ShapeChecks.Lost(others, ShapeChecks.Inventory(after, null, false), out more);
            Expect(lost == null, "{0}: disturbed {1}", name, lost);
            ShapeItem now = done.FindShape(after);
            Expect(now != null && s.Pictures.Of(now) == p && s.Pictures.Seen(file) == p, "{0}: the new picture is not there", name);
            if (now != null)
            {
                Quad old = x.Grip;
                RectD frame = old.Bounds.Inflate(0.02 + 1e-4 * (old.Bounds.Width + old.Bounds.Height));
                bool odd = x.State.Clips != null && !x.State.Clips.Plain;
                Expect(odd || frame.Contains(now.Quad.Bounds), "{0}: it is larger than the old one: {1} {2}", name, now.Quad.Bounds.Width, now.Quad.Bounds.Height);
                Expect((now.Quad.Center - old.Center).Length < 0.02 + 1e-4 * (frame.Width + frame.Height), "{0}: it is not in the middle", name);
                Matrix q = (turn == 1 ? Matrix.Identity : new Matrix(0, 1, -1, 0, 1, 0)) * now.Quad.FromUnit;
                double wide = Math.Sqrt(q.A * q.A + q.B * q.B), high = Math.Sqrt(q.C * q.C + q.D * q.D), shape = turn == 1 ? 1.5 : 1 / 1.5;
                Expect(Math.Abs(wide / high / shape - 1) < 0.021, "{0}: it is distorted: {1:0.00} x {2:0.00}", name, wide, high);
                double lean = Math.Atan2(q.B, q.A) * 180 / Math.PI - s.Doc.Pages[page].Rotate;
                lean -= 360 * Math.Round(lean / 360);
                Expect(q.Det > 0 && Math.Abs(lean) <= 45.001, "{0}: it is turned by {1:0.0} degrees or mirrored", name, lean);

                // Moved and stretched afterwards it is still the same object of the file.
                int num = ((PdfRef)now.Ref).Num;
                ShapeItem again = s.Do(after, "ảnh", delegate(PageEditor e) { e.ChangeShape(now, new LineChange { Move = Matrix.ScaleAt(1.2, 0.8, old.Center) }); }).FindShape(s.Model(page));
                Expect(again != null && again.Ref is PdfRef && ((PdfRef)again.Ref).Num == num && s.Pictures.Of(again) == p, "{0}: the new picture is not the same after it was moved", name);
                s.Undo();
            }
            Gone(s, page, x, done, shown, name);
            byte[] seen = Page(s, page);
            s.Undo();
            s.Redo();
            Expect(Checks.Difference(seen, Page(s, page)) == 0, "{0}: redo gives something else", name);
            s.Undo();
        }

        /// <summary>What was replaced must not stay in the file where others could dig it out.</summary>
        /// <param name="shown">How often the pages showed it before, 0 when nobody knows.</param>
        private static void Gone(EditSession s, int page, ShapeItem x, EditResult done, int shown, string name)
        {
            if (!(x.Ref is PdfRef) || x.Image.CryptNum != 0 || x.Image.Len < 64) return;
            MemoryStream o = new MemoryStream();
            PdfWriter.Save(s.Doc, o, done.Taken);
            byte[] now = o.ToArray();
            PdfDocument d = PdfDocument.Load(now, null);
            // Other pages may have the picture on the same list.
            for (int p = Math.Max(0, page - 1); p < s.PageCount && p < page + 2; p++) Expect(Checks.Difference(Page(s, p), Drawn(d, p)) < 0.001, "{0}: page {1} looks different in the saved file", name, p + 1);
            // The same picture may be there twice, for example with and without a mask.
            if (shown == 1 && Count(s.Doc.Data, s.Doc.Data.Length, x.Image) < 2) Expect(Count(now, now.Length, x.Image) == 0, "{0}: the old picture is still in the file", name);
        }

        private static byte[] Drawn(PdfDocument d, int page)
        {
            using (Bitmap b = Checks.Draw(d, d.Pages[page])) return Checks.Bytes(b);
        }

        /// <summary>How often a picture is shown in the whole file; 0 when that is hard to say.</summary>
        private static int Shown(EditSession s, ShapeItem x)
        {
            int num = x.Ref is PdfRef ? ((PdfRef)x.Ref).Num : 0, n = 0;
            for (Container c = x.Container; c != null; c = c.Parent)
                if (c.Kind == ContainerKind.Annotation) return 0;
            if (num == 0 || s.PageCount > 40) return 0;
            for (int p = 0; p < s.PageCount; p++)
            {
                int[] of;
                if (!shows.TryGetValue(p, out of)) shows[p] = of = s.Model(p).Shapes.ConvertAll(delegate(ShapeItem y) { return y.Kind == ShapeKind.Image && y.Ref is PdfRef ? ((PdfRef)y.Ref).Num : 0; }).ToArray();
                foreach (int k in of)
                    if (k == num) n++;
            }
            return n;
        }

        private static readonly Dictionary<int, int[]> shows = new Dictionary<int, int[]>();

        private static int Count(byte[] all, int length, PdfStream part)
        {
            int n = Math.Min(part.Len, 2000), at = part.Off + part.Len - n, found = 0;
            for (int i = 0; i + n <= length; i++)
            {
                int k = 0;
                while (k < n && all[i + k] == part.Buf[at + k]) k++;
                if (k == n) found++;
            }
            return found;
        }

        /// <summary>The same picture on many pages, such as a logo: exchanged everywhere it is still one object.</summary>
        private static void Everywhere(EditSession s, byte[] file)
        {
            if (s.PageCount < 2) return;
            for (int p = 0; p < 2; p++)
                foreach (ShapeItem x in s.Model(p).Shapes)
                {
                    if (x.Kind != ShapeKind.Image || x.Hidden || !s.Model(1 - p).Shapes.Exists(delegate(ShapeItem y) { return x.Repeats(y); })) continue;
                    Picture other = PictureFile.Read(file);
                    int n = s.Everywhere("ảnh", delegate(int page, PageModel m, PageEditor e)
                    {
                        ShapeItem o = m.Shapes.Find(delegate(ShapeItem y) { return x.Repeats(y); });
                        if (o != null) e.ChangeShape(o, new LineChange { Picture = other });
                        return o != null;
                    }, delegate(int page) { return page < 20; }, new List<string>());
                    if (n < 0) return;
                    Expect(n > 1 && other.Copies.Count == 1 && s.Model(0).Shapes.Exists(delegate(ShapeItem y) { return y.Image == other.Copies[0].Stream; }) && s.Model(1).Shapes.Exists(delegate(ShapeItem y) { return y.Image == other.Copies[0].Stream; }), "a logo is not replaced everywhere: {0} pages, {1} copies", n, other.Copies.Count);
                    s.Undo();
                    Expect(!s.IsDirty, "undoing the change of all pages leaves something behind");
                    return;
                }
        }

        private static bool Same(Quad a, Quad b, double near)
        {
            for (int i = 0; i < 4; i++)
                if ((a[i] - b[i]).Length > near + 1e-5 * b[i].Length) return false;
            return true;
        }

        private static bool Same(RectD a, RectD b) { return (a.IsEmpty && b.IsEmpty) || (Math.Abs(a.X0 - b.X0) < 0.05 && Math.Abs(a.Y0 - b.Y0) < 0.05 && Math.Abs(a.X1 - b.X1) < 0.05 && Math.Abs(a.Y1 - b.Y1) < 0.05); }
    }
}
