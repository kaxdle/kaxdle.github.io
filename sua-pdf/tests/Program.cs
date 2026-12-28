using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SuaPdf.Core;

namespace SuaPdf.Tests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string cmd = args.Length == 0 ? "test" : args[0];
            try
            {
                switch (cmd)
                {
                    case "dump":
                        return Dump(args);
                    case "glyphs":
                        return Glyphs(args);
                    case "draw":
                        {
                            PdfDocument d = PdfDocument.Load(File.ReadAllBytes(args[1]), args.Length > 4 ? args[4] : null);
                            using (System.Drawing.Bitmap b = Checks.Draw(d, d.Pages[int.Parse(args[2])])) b.Save(args[3], System.Drawing.Imaging.ImageFormat.Png);
                            return 0;
                        }
                    case "xray":
                        {
                            PdfDocument d = Checks.Load(args[1]);
                            PageModel m = PageParser.Parse(d, d.Pages[int.Parse(args[2])]);
                            double w, h;
                            m.Page.DisplaySize(out w, out h);
                            System.Drawing.Size full = new System.Drawing.Size((int)(w * 1.5), (int)(h * 1.5));
                            using (Render.PagePicture p = new Render.PagePicture(PdfWriter.BuildPage(d, m.Page), PageEditor.TextOnly(m, 0xD9480F, 0x1D4ED8)))
                            using (System.Drawing.Bitmap b = p.Draw(full, new System.Drawing.Rectangle(System.Drawing.Point.Empty, full))) b.Save(args[3], System.Drawing.Imaging.ImageFormat.Png);
                            return 0;
                        }
                    case "edit":
                        return EditChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2, args.Length > 3 ? args[3] : null);
                    case "content":
                        {
                            PdfDocument d = Checks.Load(args[1]);
                            using (Stream o = Console.OpenStandardOutput())
                            {
                                byte[] b = PageParser.PageContent(d, d.Pages[int.Parse(args[2])]);
                                o.Write(b, 0, b.Length);
                            }
                            return 0;
                        }
                    case "align":
                        {
                            PdfDocument d = Checks.Load(args[1]);
                            PageModel m = PageParser.Parse(d, d.Pages[args.Length > 2 ? int.Parse(args[2]) : 0]);
                            foreach (TextLine l in m.Lines) Console.WriteLine("{0,-7}{1}", Alignment.Guess(m, l), l.Text);
                            return 0;
                        }
                    case "broken":
                        {
                            PdfDocument d = Checks.Load(args[1]);
                            int lines = 0, bad = 0;
                            for (int i = 0; i < d.Pages.Count && i < 5; i++)
                                foreach (TextLine l in PageParser.Parse(d, d.Pages[i]).Lines)
                                {
                                    lines++;
                                    if (l.Broken.Length == 0 || l.Hidden) continue;
                                    bad++;
                                    Console.WriteLine("page {0} [{1} {2}] '{3}' in '{4}'", i + 1, l.Font.Subtype, l.Font.Name, l.Broken, l.Text);
                                }
                            Console.WriteLine("{0}: {1} lines, {2} problems", Path.GetFileName(args[1]), lines, bad);
                            return bad == 0 ? 0 : 1;
                        }
                    case "fonts":
                        {
                            Stopwatch w = Stopwatch.StartNew();
                            Console.WriteLine("{0} font families, read in {1} ms", new List<string>(EditChecks.Library.Families).Count, w.ElapsedMilliseconds);
                            if (args.Length < 2) return 0;
                            // Which installed font would stand in for each font of the file.
                            PdfDocument d = Checks.Load(args[1]);
                            HashSet<string> seen = new HashSet<string>();
                            for (int i = 0; i < d.Pages.Count && i < 5; i++)
                                foreach (TextOp t in PageParser.Parse(d, d.Pages[i]).Texts)
                                {
                                    PdfFont f = t.State.Font;
                                    if (!seen.Add(f.Name) || f.Vertical) continue;
                                    FontFace same = EditChecks.Library.FindSame(f), near = EditChecks.Library.FindSimilar(f, "Aa");
                                    Console.WriteLine("font {0}{1}{2}{3}{4} -> {5} | {6}", f.Name, f.Serif ? " serif" : "", f.Fixed ? " fixed" : "", f.Bold ? " bold" : "", f.Italic ? " italic" : "", same == null ? "-" : same.ToString(), near);
                                }
                            return 0;
                        }
                    case "bench":
                        return Bench(args[1], args.Length > 2 ? int.Parse(args[2]) : 3);
                    case "apply":
                        return Apply(args);
                    case "list":
                        return ShapeChecks.List(args[1], args.Length > 2 ? int.Parse(args[2]) : 0);
                    case "pictures":
                        return PictureChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2, args.Length > 3 ? int.Parse(args[3]) : 100);
                    case "shape":
                        return Shape(args);
                    case "shapes":
                        return ShapeChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2);
                    case "session":
                        return SessionChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2);
                    case "ink":
                        return InkChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2, new[] { 1.13, 1.6, 2.4 });
                    case "lines":
                        return Lines(args[1], args[2]);
                    case "letters":
                        return FontChecks.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 0, args.Length > 3 ? args[3] : null);
                    case "rewrite":
                        return Checks.Rewrite(args[1], args.Length > 2 ? int.Parse(args[2]) : 3, true);
                }
            }
            catch (PdfException e)
            {
                Console.WriteLine("PDF: " + e.Message);
                return 3;
            }
            Console.Error.WriteLine("Không rõ lệnh: " + cmd);
            return 2;
        }

        /// <summary>Glyph origins, one per line, for comparison with other PDF engines.</summary>
        private static int Glyphs(string[] args)
        {
            PdfDocument d = Checks.Load(args[1]);
            StringBuilder sb = new StringBuilder();
            foreach (PdfPage p in d.Pages)
            {
                if (p.Index >= 12) break;
                foreach (TextOp t in PageParser.Parse(d, p).Texts)
                {
                    // PDFium's text API does not look into annotations.
                    if (t.Hidden || InAnnotation(t.Container)) continue;
                    for (int i = 0; i < t.Glyphs.Length; i++)
                    {
                        Glyph g = t.Glyphs[i];
                        if (!g.Char.Known || g.Char.Text.Trim().Length == 0) continue;
                        double x = g.X, y = t.State.Ts;
                        PointD o = t.State.Font.Vertical
                            ? t.ToPage.Apply(-g.Char.OriginX * t.State.FontSize, -g.X - g.Char.OriginY * t.State.FontSize)
                            : t.ToPage.Apply(x, y);
                        sb.Append(p.Index).Append('\t').Append(o.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append('\t')
                            .Append(o.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append('\t').Append(g.Char.Text).Append('\n');
                    }
                }
            }
            Console.Write(sb.ToString());
            return 0;
        }

        /// <summary>Times opening, parsing and drawing: one line per file, milliseconds.</summary>
        private static int Bench(string file, int maxPages)
        {
            byte[] data = File.ReadAllBytes(file);
            Stopwatch w = Stopwatch.StartNew();
            PdfDocument d = PdfDocument.Load(data, Environment.GetEnvironmentVariable("PASSWORD"));
            long load = w.ElapsedMilliseconds, parse = 0, build = 0, draw = 0, size = 0;
            for (int i = 0; i < d.Pages.Count && i < maxPages; i++)
            {
                w.Restart();
                PageParser.Parse(d, d.Pages[i]);
                parse = Math.Max(parse, w.ElapsedMilliseconds);
                w.Restart();
                byte[] b = PdfWriter.BuildPage(d, d.Pages[i]);
                build = Math.Max(build, w.ElapsedMilliseconds);
                size = Math.Max(size, b.Length);
                w.Restart();
                Checks.Draw(d, d.Pages[i]).Dispose();
                draw = Math.Max(draw, w.ElapsedMilliseconds);
            }
            w.Restart();
            MemoryStream ms = new MemoryStream();
            PdfWriter.Save(d, ms);
            Console.WriteLine("bench size {0} pages {1} load {2} parse {3} build {4} page {5} draw {6} save {7} saved {8} {9}", data.Length, d.Pages.Count, load, parse, build, size, draw, w.ElapsedMilliseconds, ms.Length, Path.GetFileName(file));
            return 0;
        }

        /// <summary>apply FILE PAGE "text on the line" OUT key=value ...: one edit from the command line.</summary>
        private static int Apply(string[] args)
        {
            PdfDocument d = Checks.Load(args[1]);
            PdfPage p = d.Pages[int.Parse(args[2])];
            PageModel m = PageParser.Parse(d, p);
            TextLine l = m.Lines.Find(x => x.Text.Contains(args[3]));
            LineChange c = new LineChange();
            PageEditor e = new PageEditor(m, EditChecks.Library, new EmbeddedFonts(d));
            bool delete = false;
            for (int i = 5; i < args.Length; i++)
            {
                string k = args[i].Split('=')[0], v = args[i].Substring(Math.Min(args[i].Length, k.Length + 1));
                if (k == "text") c.Text = v;
                if (k == "rotate") c.Move = c.Move * Matrix.RotateAt(double.Parse(v), l.At(l.End / 2, 0));
                if (k == "scale") c.Move = c.Move * Matrix.ScaleAt(double.Parse(v), l.Origin);
                if (k == "move") c.Move = c.Move * Matrix.Translate(double.Parse(v.Split(',')[0]), double.Parse(v.Split(',')[1]));
                if (k == "color") c.Color = Convert.ToInt32(v, 16);
                if (k == "alpha") c.Alpha = double.Parse(v);
                if (k == "font") c.Font = EditChecks.Library.Find(v, false, false);
                if (k == "front") c.ToFront = true;
                if (k == "respace") c.Respace = true;
                if (k == "keep") c.Keep = (Edge)Enum.Parse(typeof(Edge), v);
                if (k == "like")
                {
                    TextLine o = m.Lines.Find(x => x.Text.Contains(v));
                    c.TakeFormat(m, l, m, o);
                }
                if (k == "fit") c.FitWidth = true;
                if (k == "delete") delete = true;
            }
            if (delete) e.DeleteLine(l);
            else e.ChangeLine(l, c);
            EditResult r = e.Apply();
            foreach (string n in r.Notes) Console.WriteLine("note: " + n);
            Console.WriteLine("found: " + r.FindLine(PageParser.Parse(d, p)));
            using (FileStream o = File.Create(args[4])) PdfWriter.Save(d, o);
            return 0;
        }

        /// <summary>shape FILE PAGE Z[,Z...] OUT key=value ...: the same edit to some shapes, numbered as "list" shows them.</summary>
        private static int Shape(string[] args)
        {
            EditSession s = new EditSession(args[1], File.ReadAllBytes(args[1]), Environment.GetEnvironmentVariable("PASSWORD"), EditChecks.Library);
            int page = int.Parse(args[2]);
            List<string> which = new List<string>(args[3].Split(','));
            PageModel m = s.Model(page);
            s.Do(m, "x", delegate(PageEditor e)
            {
                foreach (ShapeItem x in m.Shapes)
                {
                    if (!(args[3] == "pictures" ? x.Kind == ShapeKind.Image && !x.Stencil : args[3] == "all" ? x.Container.Kind == ContainerKind.Page : which.Contains(x.Z.ToString()))) continue;
                    LineChange c = new LineChange();
                    bool delete = false;
                    for (int i = 5; i < args.Length; i++)
                    {
                        string k = args[i].Split('=')[0], v = args[i].Substring(Math.Min(args[i].Length, k.Length + 1));
                        double[] n = v.Length == 0 || k == "picture" || k == "color" ? null : Array.ConvertAll(v.Split(','), double.Parse);
                        Quad g = x.Grip;
                        Matrix back;
                        if (k == "move") c.Move = c.Move * Matrix.Translate(n[0], n[1]);
                        if (k == "rotate") c.Move = c.Move * Matrix.RotateAt(n[0], g.Center);
                        if (k == "stretch" && g.FromUnit.TryInvert(out back)) c.Move = back * new Matrix(n[0], 0, 0, n[1], 0, 0) * g.FromUnit * c.Move;
                        if (k == "color") c.Color = Convert.ToInt32(v, 16);
                        if (k == "alpha") c.Alpha = n[0];
                        if (k == "picture") c.Picture = s.Pictures.Seen(File.ReadAllBytes(v)) ?? Render.PictureFile.Read(File.ReadAllBytes(v));
                        if (k == "hue")
                        {
                            c.Picture = new Render.Recoloring(s, s.Pictures.Of(x)).Fine(n[0]);
                            c.SamePlace = true;
                        }
                        delete |= k == "delete";
                    }
                    if (delete) e.DeleteShape(x);
                    else e.ChangeShape(x, c);
                }
            });
            s.Save(args[4]);
            return 0;
        }

        private static bool InAnnotation(Container c)
        {
            for (; c != null; c = c.Parent)
                if (c.Kind == ContainerKind.Annotation) return true;
            return false;
        }

        /// <summary>Compares the lines of all pages with those in a text file, in any order.</summary>
        private static int Lines(string file, string list)
        {
            PdfDocument d = Checks.Load(file);
            List<string> wanted = new List<string>(File.ReadAllText(list, Encoding.UTF8).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            int bad = 0, all = wanted.Count;
            foreach (PdfPage p in d.Pages)
                foreach (TextLine l in PageParser.Parse(d, p).Lines)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (char c in l.Text) sb.Append(PdfFont.IsPlaceholder(c) ? '?' : c);
                    if (wanted.Remove(sb.ToString())) continue;
                    bad++;
                    Console.WriteLine("read, but not in the list: " + sb);
                }
            foreach (string s in wanted) Console.WriteLine("not read: " + s);
            Console.WriteLine("{0}: {1} lines, {2} problems", Path.GetFileName(file), all, bad + wanted.Count);
            return bad + wanted.Count == 0 ? 0 : 1;
        }

        private static int Dump(string[] args)
        {
            PdfDocument d = Checks.Load(args[1]);
            int only = args.Length > 2 ? int.Parse(args[2]) : -1;
            Console.WriteLine("version {0}, {1} pages, repaired={2}", d.Version, d.Pages.Count, d.WasRepaired);
            foreach (PdfPage p in d.Pages)
            {
                if (only >= 0 && p.Index != only) continue;
                PageModel m = PageParser.Parse(d, p);
                Console.WriteLine("--- page {0}: {1} text ops, {2} shapes, {3} lines", p.Index + 1, m.Texts.Count, m.Shapes.Count, m.Lines.Count);
                foreach (TextLine l in m.Lines)
                    Console.WriteLine("{0} {1,6:0.0}deg {2,5:0.0}pt {3}{4}{5}{6} [{7}] {8}", l.Origin, l.Angle, l.Size, l.Covered ? "C" : "-", l.Invisible ? "I" : "-", l.Hidden ? "H" : "-",
                        l.Twins.Count > 0 ? "T" : "-", l.Font.Name, l.Text);
            }
            return 0;
        }
    }
}
