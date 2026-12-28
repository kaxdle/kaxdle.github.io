using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>Executes page content and records every text operator and every painted shape.</summary>
    public sealed class PageParser
    {
        private const int MaxDepth = 16, MaxOutlinePoints = 600;

        private sealed class Marked
        {
            public int Start, End;
            public bool HidesContent;
            public Span Span;
        }

        private readonly PdfDocument doc;
        private readonly PageModel model;
        private int z;
        private readonly HashSet<int> hiddenLayers = new HashSet<int>();
        private readonly HashSet<PdfStream> active = new HashSet<PdfStream>();
        private int hiddenDepth;

        private PageParser(PdfDocument doc, PdfPage page)
        {
            this.doc = doc;
            model = new PageModel { Doc = doc, Page = page };
            FindHiddenLayers();
        }

        public static PageModel Parse(PdfDocument doc, PdfPage page)
        {
            PageParser p = new PageParser(doc, page);
            p.RunPage();
            foreach (TextOp t in p.model.Texts) Show(t, t.Bounds);
            foreach (ShapeItem s in p.model.Shapes)
                if (s.Content == null) Show(s, s.Bounds);
            Coverage.Mark(p.model);
            Spans.Read(p.model);
            p.model.Lines = LineBuilder.Build(p.model);
            return p.model;
        }

        private static void Show(PageItem it, RectD b)
        {
            if (it.Hidden || b.IsEmpty) return;
            for (Container c = it.Container; c.Parent != null; c = c.Parent) c.Shown.Add(b);
        }

        /// <summary>All content streams of a page joined the way a viewer sees them.</summary>
        public static byte[] PageContent(PdfDocument doc, PdfPage page)
        {
            PdfObj c = doc.Get(page.Dict, "Contents");
            PdfStream s = c as PdfStream;
            if (s != null) return doc.Decode(s);
            PdfArray a = c as PdfArray;
            ByteWriter w = new ByteWriter();
            if (a != null)
                foreach (PdfObj o in a.Items)
                {
                    s = doc.Resolve(o) as PdfStream;
                    if (s == null) continue;
                    byte[] b = doc.Decode(s);
                    w.Bytes(b).Byte('\n');
                }
            return w.ToArray();
        }

        private void RunPage()
        {
            Container root = new Container
            {
                Kind = ContainerKind.Page,
                Data = PageContent(doc, model.Page),
                Resources = model.Page.Resources
            };
            model.Root = root;
            model.Containers.Add(root);
            GState gs = new GState();
            gs.Clip = model.Page.Box;
            new Runner(this, root).Run(gs);
            RunAnnotations();
        }

        // ---------------------------------------------------------------- layers

        private void FindHiddenLayers()
        {
            PdfDict oc = doc.GetDict(doc.Root, "OCProperties");
            PdfDict d = oc == null ? null : doc.GetDict(oc, "D");
            if (d == null) return;
            if (doc.GetName(d, "BaseState") == "OFF") AddRefs(doc.GetArray(oc, "OCGs"), true);
            AddRefs(doc.GetArray(d, "ON"), false);
            AddRefs(doc.GetArray(d, "OFF"), true);
        }

        private void AddRefs(PdfArray a, bool hide)
        {
            if (a == null) return;
            foreach (PdfObj o in a.Items)
            {
                PdfRef r = o as PdfRef;
                if (r == null) continue;
                if (hide) hiddenLayers.Add(r.Num);
                else hiddenLayers.Remove(r.Num);
            }
        }

        private bool IsHiddenLayer(PdfObj oc)
        {
            if (oc == null || hiddenLayers.Count == 0) return false;
            PdfRef r = oc as PdfRef;
            if (r != null && hiddenLayers.Contains(r.Num)) return true;
            PdfDict d = doc.Resolve(oc) as PdfDict;
            if (d == null || doc.GetName(d, "Type") != "OCMD") return false;
            PdfObj g = d["OCGs"];
            PdfArray list = doc.Resolve(g) as PdfArray ?? new PdfArray(new[] { g });
            int on = 0, off = 0;
            foreach (PdfObj o in list.Items)
            {
                PdfRef m = o as PdfRef;
                if (m == null) continue;
                if (hiddenLayers.Contains(m.Num)) off++;
                else on++;
            }
            if (on + off == 0) return false;
            switch (doc.GetName(d, "P"))
            {
                case "AllOn": return off > 0;
                case "AnyOff": return off == 0;
                case "AllOff": return on > 0;
            }
            return on == 0;
        }

        // ---------------------------------------------------------------- annotations

        private void RunAnnotations()
        {
            PdfArray annots = doc.GetArray(model.Page.Dict, "Annots");
            if (annots == null) return;
            for (int i = 0; i < annots.Count; i++)
            {
                PdfDict a = doc.Resolve(annots[i]) as PdfDict;
                if (a == null) continue;
                string sub = doc.GetName(a, "Subtype");
                if (sub == "Popup" || sub == "Link") continue;
                double[] r = doc.GetNums(a, "Rect", 4);
                if (r == null) continue;
                RectD rect = new RectD(r[0], r[1], r[2], r[3]);
                int flags = doc.GetInt(a, "F", 0);
                bool hidden = (flags & (2 | 32)) != 0 || IsHiddenLayer(a["OC"]);

                Container c = new Container
                {
                    Kind = ContainerKind.Annotation,
                    Parent = model.Root,
                    AnnotIndex = i,
                    AnnotSubtype = sub,
                    Data = new byte[0],
                    Resources = new PdfDict(),
                    Outer = new GState()
                };
                ShapeItem item = new ShapeItem
                {
                    Kind = ShapeKind.Annotation,
                    Container = model.Root,
                    Content = c,
                    Z = z++,
                    Bounds = rect,
                    Quad = Quad.FromRect(rect, Matrix.Identity),
                    State = new GState(),
                    Hidden = hidden
                };
                model.Shapes.Add(item);

                PdfRef sref;
                PdfStream ap = Appearance(a, out sref);
                if (ap == null) continue;
                c.Stream = ap;
                c.StreamNum = sref == null ? 0 : sref.Num;
                c.Resources = doc.GetDict(ap.Dict, "Resources") ?? model.Page.Resources;
                try
                {
                    c.Data = doc.Decode(ap);
                }
                catch (PdfException)
                {
                    continue;
                }
                model.Containers.Add(c);

                double[] m = doc.GetNums(ap.Dict, "Matrix", 6), b = doc.GetNums(ap.Dict, "BBox", 4);
                Matrix fm = m == null ? Matrix.Identity : new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                RectD box = b == null ? new RectD(0, 0, rect.Width, rect.Height) : new RectD(b[0], b[1], b[2], b[3]);
                RectD t = Quad.FromRect(box, fm).Bounds;
                double sx = t.Width > 1e-9 ? rect.Width / t.Width : 1, sy = t.Height > 1e-9 ? rect.Height / t.Height : 1;
                GState gs = new GState();
                gs.Ctm = fm * new Matrix(sx, 0, 0, sy, rect.X0 - t.X0 * sx, rect.Y0 - t.Y0 * sy);
                gs.Clip = rect;
                c.Box = box;
                c.HasBox = true;
                if (sub == "Highlight") gs.Blend = true;
                if (hidden) hiddenDepth++;
                new Runner(this, c).Run(gs);
                if (hidden) hiddenDepth--;
            }
        }

        private PdfStream Appearance(PdfDict annot, out PdfRef num)
        {
            num = null;
            PdfDict ap = doc.GetDict(annot, "AP");
            if (ap == null) return null;
            PdfObj raw = ap["N"], n = doc.Resolve(raw);
            PdfDict states = n as PdfDict;
            if (states != null)
            {
                string s = doc.GetName(annot, "AS");
                if (s == null) return null;
                raw = states[s];
                n = doc.Resolve(raw);
            }
            num = raw as PdfRef;
            return n as PdfStream;
        }

        // ---------------------------------------------------------------- content

        /// <summary>Executes one container.</summary>
        private sealed class Runner
        {
            private readonly PageParser owner;
            private readonly PdfDocument doc;
            private readonly PageModel model;
            private readonly Container c;
            private readonly byte[] data;

            private GState gs;
            private SaveFrame frame;
            private readonly List<Marked> marks = new List<Marked>();
            private int hiddenHere;

            // operands of the current operator
            private readonly double[] num = new double[40];
            private int nums;
            private readonly List<PdfObj> objs = new List<PdfObj>();

            // text object
            private Matrix tm = Matrix.Identity, tlm = Matrix.Identity;
            private TextOp last;
            private bool inText;

            // current path, already in page space
            private readonly List<PointD> pts = new List<PointD>();
            private readonly List<int> subs = new List<int>();
            private RectD pathBox = RectD.Empty;
            private int pathStart = -1, clipRule;
            private PointD cur, start;
            private bool simpleRect, mixed;
            private Matrix pathCtm;

            public Runner(PageParser owner, Container c)
            {
                this.owner = owner;
                doc = owner.doc;
                model = owner.model;
                this.c = c;
                data = c.Data;
            }

            private GState Edit()
            {
                if (gs.Captured) gs = gs.Clone();
                return gs;
            }

            private GState Capture()
            {
                gs.Captured = true;
                return gs;
            }

            private bool HiddenNow { get { return owner.hiddenDepth > 0 || hiddenHere > 0; } }

            public void Run(GState initial)
            {
                gs = initial;
                c.StartCtm = gs.Ctm;
                GState first = initial.Clone();
                PdfLexer lx = new PdfLexer(data);
                int argStart = -1;
                while (lx.Next() != Tok.Eof)
                {
                    if (lx.Type == Tok.Num)
                    {
                        if (argStart < 0) argStart = lx.Start;
                        if (nums == num.Length)
                        {
                            Array.Copy(num, 1, num, 0, nums - 1);
                            nums--;
                        }
                        num[nums++] = lx.Num;
                        continue;
                    }
                    if (lx.Type != Tok.Keyword || lx.IsKeyword("true") || lx.IsKeyword("false") || lx.IsKeyword("null"))
                    {
                        if (argStart < 0) argStart = lx.Start;
                        PdfObj o = lx.ParseObject(false);
                        if (o != null) objs.Add(o);
                        continue;
                    }
                    int s = argStart < 0 ? lx.Start : argStart;
                    int code = lx.KeywordCode;
                    if (code == OpBI) InlineImage(lx, s);
                    else Execute(code, s, lx.Pos);
                    c.OpsEnd = lx.Pos;
                    argStart = -1;
                    nums = 0;
                    objs.Clear();
                }
                if (last != null) last.Follow = Follow.None;
                for (SaveFrame f = frame; f != null; f = f.Outer) c.OpenSaves++;
                c.EndsInText = inText;
                c.EndsClean = frame == null && !inText && SameStart(first, gs);
            }

            private static bool SameStart(GState a, GState b)
            {
                Matrix inv;
                return a.Ctm.TryInvert(out inv) && (b.Ctm * inv).IsIdentity && b.Gs == a.Gs && b.Clips == a.Clips
                    && b.Fill == a.Fill && b.Stroke == a.Stroke && b.LineWidth == a.LineWidth && b.CapStart == a.CapStart && b.JoinStart == a.JoinStart
                    && b.MiterStart == a.MiterStart && b.DashStart == a.DashStart
                    && b.Tc == a.Tc && b.Tw == a.Tw && b.Th == a.Th && b.Ts == a.Ts && b.Tr == a.Tr;
            }

            private const int OpBI = 'B' | 'I' << 8, OpBDC = 'B' | 'D' << 8 | 'C' << 16;

            private static double Get(double[] n, int count, int fromEnd) { return count >= fromEnd ? n[count - fromEnd] : 0; }
            private double Arg(int fromEnd) { return Get(num, nums, fromEnd); }
            private PdfObj LastObj { get { return objs.Count == 0 ? null : objs[objs.Count - 1]; } }

            private static readonly HashSet<int> PathOps = new HashSet<int>
            {
                'm', 'l', 'c', 'v', 'y', 'h', 'r' | 'e' << 8, 'S', 's', 'f', 'F', 'f' | '*' << 8, 'B', 'b', 'B' | '*' << 8, 'b' | '*' << 8, 'n', 'W', 'W' | '*' << 8
            };

            private void Execute(int code, int s, int e)
            {
                if (pathStart >= 0 && !PathOps.Contains(code)) mixed = true;
                switch (code)
                {
                    // graphics state
                    case 'q':
                        frame = new SaveFrame { Outer = frame, Saved = Capture() };
                        gs = gs.Clone();
                        break;
                    case 'Q':
                        if (frame == null)
                        {
                            c.StrayRestores.Add(new[] { s, e });
                            break;
                        }
                        if (!inText) frame.End = e;
                        gs = frame.Saved;
                        frame = frame.Outer;
                        break;
                    case 'c' | 'm' << 8:
                        if (nums >= 6) Edit().Ctm = Mat() * gs.Ctm;
                        break;
                    case 'w':
                        Edit().LineWidth = Arg(1);
                        break;
                    case 'J':
                        Edit().CapStart = s;
                        gs.CapEnd = e;
                        break;
                    case 'j':
                        Edit().JoinStart = s;
                        gs.JoinEnd = e;
                        break;
                    case 'M':
                        Edit().MiterStart = s;
                        gs.MiterEnd = e;
                        break;
                    case 'd':
                        Edit().DashStart = s;
                        gs.DashEnd = e;
                        break;
                    case 'g' | 's' << 8:
                        ApplyGs(LastObj as PdfName);
                        break;

                    // path construction
                    case 'm':
                        Begin(s);
                        MoveTo(Arg(2), Arg(1));
                        break;
                    case 'l':
                        Begin(s);
                        LineTo(gs.Ctm.Apply(Arg(2), Arg(1)));
                        break;
                    case 'c':
                        Begin(s);
                        Curve(cur, gs.Ctm.Apply(Arg(6), Arg(5)), gs.Ctm.Apply(Arg(4), Arg(3)), gs.Ctm.Apply(Arg(2), Arg(1)));
                        break;
                    case 'v':
                        Begin(s);
                        Curve(cur, cur, gs.Ctm.Apply(Arg(4), Arg(3)), gs.Ctm.Apply(Arg(2), Arg(1)));
                        break;
                    case 'y':
                        {
                            Begin(s);
                            PointD p = gs.Ctm.Apply(Arg(2), Arg(1));
                            Curve(cur, gs.Ctm.Apply(Arg(4), Arg(3)), p, p);
                            break;
                        }
                    case 'h':
                        if (subs.Count > 0) LineTo(start);
                        break;
                    case 'r' | 'e' << 8:
                        {
                            Begin(s);
                            double x = Arg(4), y = Arg(3), w = Arg(2), h = Arg(1);
                            simpleRect = subs.Count == 0;
                            MoveTo(x, y);
                            LineTo(gs.Ctm.Apply(x + w, y));
                            LineTo(gs.Ctm.Apply(x + w, y + h));
                            LineTo(gs.Ctm.Apply(x, y + h));
                            LineTo(start);
                            break;
                        }

                    // path painting
                    case 'S':
                    case 's':
                        Shape(e, false, true, false);
                        break;
                    case 'f':
                    case 'F':
                        Shape(e, true, false, false);
                        break;
                    case 'f' | '*' << 8:
                        Shape(e, true, false, true);
                        break;
                    case 'B':
                    case 'b':
                        Shape(e, true, true, false);
                        break;
                    case 'B' | '*' << 8:
                    case 'b' | '*' << 8:
                        Shape(e, true, true, true);
                        break;
                    case 'n':
                        EndPath(e);
                        break;
                    case 'W':
                        clipRule = 1;
                        break;
                    case 'W' | '*' << 8:
                        clipRule = 2;
                        break;

                    // colour
                    case 'g':
                        Edit().Fill = Device(Arg(1), Arg(1), Arg(1), s, e);
                        break;
                    case 'G':
                        Edit().Stroke = Device(Arg(1), Arg(1), Arg(1), s, e);
                        break;
                    case 'r' | 'g' << 8:
                        Edit().Fill = Device(Arg(3), Arg(2), Arg(1), s, e);
                        break;
                    case 'R' | 'G' << 8:
                        Edit().Stroke = Device(Arg(3), Arg(2), Arg(1), s, e);
                        break;
                    case 'k':
                        Edit().Fill = Cmyk(Arg(4), Arg(3), Arg(2), Arg(1), s, e);
                        break;
                    case 'K':
                        Edit().Stroke = Cmyk(Arg(4), Arg(3), Arg(2), Arg(1), s, e);
                        break;
                    case 'c' | 's' << 8:
                        Edit().Fill = SetSpace(s, e);
                        break;
                    case 'C' | 'S' << 8:
                        Edit().Stroke = SetSpace(s, e);
                        break;
                    case 's' | 'c' << 8:
                    case 's' | 'c' << 8 | 'n' << 16:
                        Edit().Fill = SetColor(gs.Fill, s, e);
                        break;
                    case 'S' | 'C' << 8:
                    case 'S' | 'C' << 8 | 'N' << 16:
                        Edit().Stroke = SetColor(gs.Stroke, s, e);
                        break;

                    // painting objects
                    case 's' | 'h' << 8:
                        Add(new ShapeItem { Kind = ShapeKind.Shading, Fill = true, Opaque = gs.OpaqueFill, Quad = Quad.FromRect(gs.Clip, Matrix.Identity) }, s, e);
                        break;
                    case 'D' | 'o' << 8:
                        DoXObject(LastObj as PdfName, s, e);
                        break;

                    // text state
                    case 'T' | 'c' << 8:
                        Edit().Tc = Arg(1);
                        break;
                    case 'T' | 'w' << 8:
                        Edit().Tw = Arg(1);
                        break;
                    case 'T' | 'z' << 8:
                        Edit().Th = Arg(1) / 100;
                        break;
                    case 'T' | 'L' << 8:
                        Edit().Tl = Arg(1);
                        break;
                    case 'T' | 's' << 8:
                        Edit().Ts = Arg(1);
                        break;
                    case 'T' | 'r' << 8:
                        Edit().Tr = (int)Arg(1);
                        break;
                    case 'T' | 'f' << 8:
                        SetFont(LastObj as PdfName, Arg(1));
                        break;

                    // text positioning
                    case 'B' | 'T' << 8:
                        tm = tlm = Matrix.Identity;
                        inText = true;
                        last = null;
                        break;
                    case 'E' | 'T' << 8:
                        Follows(Follow.None);
                        inText = false;
                        break;
                    case 'T' | 'd' << 8:
                        NextLine(Arg(2), Arg(1));
                        break;
                    case 'T' | 'D' << 8:
                        Edit().Tl = -Arg(1);
                        NextLine(Arg(2), Arg(1));
                        break;
                    case 'T' | 'm' << 8:
                        if (nums < 6) break;
                        Follows(Follow.None);
                        tm = tlm = Mat();
                        break;
                    case 'T' | '*' << 8:
                        NextLine(0, -gs.Tl);
                        break;

                    // text showing
                    case 'T' | 'j' << 8:
                        Show('j', s, e);
                        break;
                    case 'T' | 'J' << 8:
                        Show('J', s, e);
                        break;
                    case '\'':
                        NextLine(0, -gs.Tl);
                        Show('\'', s, e);
                        break;
                    case '"':
                        {
                            double aw = Arg(2), ac = Arg(1);
                            Edit().Tw = aw;
                            gs.Tc = ac;
                            NextLine(0, -gs.Tl);
                            Show('"', s, e);
                            break;
                        }

                    // marked content
                    case 'B' | 'M' << 8 | 'C' << 16:
                        marks.Add(new Marked { Start = s, End = e });
                        break;
                    case OpBDC:
                        BeginMarked(s, e);
                        break;
                    case 'E' | 'M' << 8 | 'C' << 16:
                        if (marks.Count == 0) break;
                        if (marks[marks.Count - 1].HidesContent) hiddenHere--;
                        marks.RemoveAt(marks.Count - 1);
                        break;
                }
            }

            private Matrix Mat() { return new Matrix(Arg(6), Arg(5), Arg(4), Arg(3), Arg(2), Arg(1)); }

            // ------------------------------------------------------------ state helpers

            private void ApplyGs(PdfName name)
            {
                if (name == null) return;
                PdfDict all = doc.GetDict(c.Resources, "ExtGState"), d = all == null ? null : doc.GetDict(all, name.Value);
                if (d == null) return;
                GState g = Edit();
                g.Gs = new GsChain(name.Value, g.Gs);
                g.FillAlpha = doc.GetNum(d, "ca", g.FillAlpha);
                g.StrokeAlpha = doc.GetNum(d, "CA", g.StrokeAlpha);
                g.LineWidth = doc.GetNum(d, "LW", g.LineWidth);
                PdfObj bm = doc.Get(d, "BM");
                PdfArray ba = bm as PdfArray;
                PdfName bn = (ba != null ? doc.Resolve(ba[0]) : bm) as PdfName;
                if (bn != null) g.Blend = bn.Value != "Normal" && bn.Value != "Compatible";
                PdfObj sm = doc.Get(d, "SMask");
                if (sm != null) g.SoftMask = !(sm is PdfName);
                PdfArray f = doc.GetArray(d, "Font");
                PdfDict fd = f == null ? null : doc.Resolve(f[0]) as PdfDict;
                if (fd == null) return;
                g.Font = doc.FontFor(fd);
                g.FontName = null;
                PdfNum size = doc.Resolve(f[1]) as PdfNum;
                g.FontSize = size == null ? 1 : size.Value;
            }

            private void SetFont(PdfName name, double size)
            {
                GState g = Edit();
                g.FontSize = size;
                if (name == null) return;
                PdfDict all = doc.GetDict(c.Resources, "Font"), d = all == null ? null : doc.GetDict(all, name.Value);
                g.FontName = name.Value;
                g.Font = doc.FontFor(d ?? doc.FallbackFontDict);
            }

            private static Paint Device(double r, double g, double b, int s, int e)
            {
                return new Paint { R = r, G = g, B = b, SpaceStart = -1, ColorStart = s, ColorEnd = e };
            }

            private static Paint Cmyk(double cy, double m, double y, double k, int s, int e)
            {
                return Device((1 - cy) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k), s, e);
            }

            private Paint SetSpace(int s, int e)
            {
                PdfName n = LastObj as PdfName;
                PdfObj space = n;
                PdfDict all = doc.GetDict(c.Resources, "ColorSpace");
                if (n != null && all != null && all.Has(n.Value)) space = doc.Get(all, n.Value);
                return new Paint { SpaceStart = s, SpaceEnd = e, ColorStart = s, ColorEnd = s, Space = space, IsPattern = ColorSpaces.IsPattern(doc, space) };
            }

            private Paint SetColor(Paint old, int s, int e)
            {
                Paint p = new Paint { SpaceStart = old.SpaceStart, SpaceEnd = old.SpaceEnd, Space = old.Space, ColorStart = s, ColorEnd = e };
                if (LastObj is PdfName)
                {
                    p.IsPattern = true;
                    p.R = p.G = p.B = 0.5;
                    return p;
                }
                double[] v = new double[nums];
                Array.Copy(num, v, nums);
                ColorSpaces.ToRgb(doc, old.Space, v, out p.R, out p.G, out p.B);
                return p;
            }

            private Span OpenSpan()
            {
                for (int i = marks.Count - 1; i >= 0; i--)
                    if (marks[i].Span != null) return marks[i].Span;
                return null;
            }

            private void BeginMarked(int s, int e)
            {
                Marked m = new Marked { Start = s, End = e };
                PdfObj p = LastObj;
                PdfName tag = objs.Count > 0 ? objs[0] as PdfName : null, pn = objs.Count > 1 ? p as PdfName : null;
                PdfObj raw = p;
                if (pn != null)
                {
                    PdfDict all = doc.GetDict(c.Resources, "Properties");
                    raw = all == null ? null : all[pn.Value];
                }
                PdfDict d = raw is PdfName ? null : doc.Resolve(raw) as PdfDict;
                if (tag != null && tag.Value == "OC" && owner.IsHiddenLayer(raw)) m.HidesContent = true;
                if (d != null && d.Has("ActualText"))
                {
                    PdfStr said = doc.Get(d, "ActualText") as PdfStr;
                    m.Span = new Span { Container = c, Start = s, End = e, Text = said == null ? "" : said.Text, Outer = OpenSpan() };
                    if (m.Span.Outer != null) m.Span.Outer.HasInner = true;
                }
                if (m.HidesContent) hiddenHere++;
                marks.Add(m);
            }

            // ------------------------------------------------------------ paths

            private void Begin(int s)
            {
                if (pathStart < 0)
                {
                    pathStart = s;
                    pathCtm = gs.Ctm;
                }
                simpleRect = false;
            }

            private void MoveTo(double x, double y)
            {
                cur = start = gs.Ctm.Apply(x, y);
                subs.Add(pts.Count);
                pts.Add(cur);
                pathBox.Add(cur);
            }

            private void LineTo(PointD p)
            {
                if (subs.Count == 0)
                {
                    subs.Add(0);
                    start = p;
                }
                cur = p;
                pathBox.Add(p);
                if (pts.Count < MaxOutlinePoints * 4) pts.Add(p);
            }

            private void Curve(PointD a, PointD b, PointD c1, PointD d)
            {
                const int Steps = 8;
                for (int i = 1; i <= Steps; i++)
                {
                    double t = i / (double)Steps, u = 1 - t;
                    LineTo(a * (u * u * u) + b * (3 * u * u * t) + c1 * (3 * u * t * t) + d * (t * t * t));
                }
            }

            private void Shape(int e, bool fill, bool stroke, bool evenOdd)
            {
                if (!pathBox.IsEmpty && pathStart >= 0)
                {
                    ShapeItem it = new ShapeItem { Kind = ShapeKind.Path, Fill = fill, Stroke = stroke, EvenOdd = evenOdd, HasClip = clipRule != 0, Mixed = mixed, PathCtm = pathCtm };
                    RectD b = pathBox;
                    if (stroke) b = b.Inflate(Math.Max(0.1, gs.LineWidth * Math.Sqrt(Math.Abs(gs.Ctm.Det)) / 2));
                    if (simpleRect && pts.Count == 5) it.Quad = new Quad(pts[0], pts[1], pts[2], pts[3]);
                    else
                    {
                        it.Quad = Quad.FromRect(pathBox, Matrix.Identity);
                        if (pts.Count <= MaxOutlinePoints)
                        {
                            it.Outline = new PointD[subs.Count][];
                            for (int i = 0; i < subs.Count; i++)
                            {
                                int from = subs[i], to = i + 1 < subs.Count ? subs[i + 1] : pts.Count;
                                it.Outline[i] = pts.GetRange(from, to - from).ToArray();
                            }
                        }
                    }
                    it.Opaque = fill && gs.OpaqueFill && (it.Outline != null || simpleRect);
                    it.Bounds = b;
                    Add(it, pathStart, e);
                    if (!it.Hidden) model.Rules.AddPath(pts, subs, stroke, gs.Clip);
                }
                EndPath(e);
            }

            private void EndPath(int e)
            {
                if (clipRule != 0)
                {
                    RectD r = pathBox.IsEmpty ? new RectD(0, 0, 0, 0) : pathBox;
                    Edit().Clip = gs.Clip.Intersect(r);
                    gs.OwnClip = gs.OwnClip.Intersect(r);
                    gs.Clips = new ClipChain(pathStart < 0 ? e : pathStart, PdfLexer.KeywordStart(data, e), gs.Ctm, gs.Clips, IsBox());
                }
                clipRule = 0;
                pts.Clear();
                subs.Clear();
                pathBox = RectD.Empty;
                pathStart = -1;
                simpleRect = mixed = false;
            }

            /// <summary>The path is one upright box, or nothing at all.</summary>
            private bool IsBox()
            {
                if (subs.Count > 1 || pts.Count > 5) return false;
                for (int i = 0; i < pts.Count; i++)
                {
                    PointD d = pts[(i + 1) % pts.Count] - pts[i];
                    if (Math.Abs(d.X) > 0.01 && Math.Abs(d.Y) > 0.01) return false;
                }
                return true;
            }

            private void Add(ShapeItem it, int s, int e)
            {
                it.Container = c;
                it.Start = s;
                it.End = e;
                it.State = Capture();
                it.Frame = frame;
                it.Z = owner.z++;
                it.Hidden = HiddenNow;
                if (it.Kind != ShapeKind.Path) it.Bounds = it.Quad.Bounds;
                it.Extent = it.Bounds;
                it.Bounds = it.Bounds.Intersect(gs.Clip);
                if (it.Bounds.IsEmpty) it.Opaque = false;
                model.Shapes.Add(it);
            }

            // ------------------------------------------------------------ images and forms

            private void DoXObject(PdfName name, int s, int e)
            {
                if (name == null) return;
                PdfDict all = doc.GetDict(c.Resources, "XObject");
                if (all == null) return;
                for (Container k = c; k != null; k = k.Borrows ? k.Parent : null)
                {
                    int n;
                    k.Uses.TryGetValue(name.Value, out n);
                    k.Uses[name.Value] = n + 1;
                }
                PdfObj raw = all[name.Value];
                PdfStream x = doc.Resolve(raw) as PdfStream;
                if (x == null) return;
                bool off = owner.IsHiddenLayer(x.Dict["OC"]);
                if (off) hiddenHere++;
                if (doc.GetName(x.Dict, "Subtype") == "Form" || x.Dict.Has("BBox")) RunForm(name.Value, x, raw as PdfRef, s, e);
                else
                {
                    PdfBool mask = doc.Get(x.Dict, "ImageMask") as PdfBool;
                    bool solid = !(mask != null && mask.Value) && doc.Get(x.Dict, "SMask") == null && doc.Get(x.Dict, "Mask") == null;
                    Add(new ShapeItem
                    {
                        Kind = ShapeKind.Image,
                        Fill = true,
                        Quad = Quad.FromRect(new RectD(0, 0, 1, 1), gs.Ctm),
                        Opaque = solid && gs.OpaqueFill,
                        PixelWidth = doc.GetInt(x.Dict, "Width", 0),
                        PixelHeight = doc.GetInt(x.Dict, "Height", 0),
                        Image = x,
                        Name = name.Value,
                        Ref = raw,
                        Stencil = mask != null && mask.Value
                    }, s, e);
                }
                if (off) hiddenHere--;
            }

            private void RunForm(string name, PdfStream x, PdfRef r, int s, int e)
            {
                if (c.Depth >= MaxDepth || !owner.active.Add(x)) return;
                try
                {
                    Container f = new Container
                    {
                        Kind = ContainerKind.Form,
                        Parent = c,
                        Stream = x,
                        StreamNum = r == null ? 0 : r.Num,
                        DoStart = s,
                        DoEnd = e,
                        DoName = name,
                        Depth = c.Depth + 1,
                        Order = c.ChildForms++,
                        Outer = Capture(),
                        Resources = doc.GetDict(x.Dict, "Resources") ?? c.Resources
                    };
                    double[] m = doc.GetNums(x.Dict, "Matrix", 6), b = doc.GetNums(x.Dict, "BBox", 4);
                    GState g = gs.Clone();
                    if (m != null) g.Ctm = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]) * gs.Ctm;
                    Quad q = b == null ? Quad.FromRect(gs.Clip, Matrix.Identity) : Quad.FromRect(new RectD(b[0], b[1], b[2], b[3]), g.Ctm);
                    if (b != null)
                    {
                        g.Clip = g.Clip.Intersect(q.Bounds);
                        f.Box = new RectD(b[0], b[1], b[2], b[3]);
                        f.HasBox = true;
                    }
                    g.OwnClip = RectD.Infinite;
                    g.Clips = null;
                    g.FontName = null;
                    g.Fill = gs.Fill.AsInherited();
                    g.Stroke = gs.Stroke.AsInherited();
                    g.Gs = null;
                    g.CapStart = g.CapEnd = g.JoinStart = g.JoinEnd = g.MiterStart = g.MiterEnd = g.DashStart = g.DashEnd = 0;
                    if (doc.Get(x.Dict, "Group") != null)
                    {
                        g.GroupAlpha = gs.GroupAlpha * gs.FillAlpha * (gs.Blend || gs.SoftMask ? 0.5 : 1);
                        g.FillAlpha = g.StrokeAlpha = 1;
                        g.Blend = g.SoftMask = false;
                    }
                    Add(new ShapeItem { Kind = ShapeKind.Form, Quad = q, Content = f, Name = name, Ref = r }, s, e);
                    try
                    {
                        f.Data = doc.Decode(x);
                    }
                    catch (PdfException)
                    {
                        f.Data = new byte[0];
                    }
                    model.Containers.Add(f);
                    bool hide = HiddenNow;
                    if (hide) owner.hiddenDepth++;
                    new Runner(owner, f).Run(g);
                    if (hide) owner.hiddenDepth--;
                }
                finally
                {
                    owner.active.Remove(x);
                }
            }

            private void InlineImage(PdfLexer lx, int s)
            {
                PdfDict d = new PdfDict();
                while (lx.Next() != Tok.Eof && !lx.IsKeyword("ID"))
                {
                    if (lx.Type != Tok.Name) continue;
                    string key = lx.Text;
                    lx.Next();
                    if (lx.IsKeyword("ID")) break;
                    PdfObj v = lx.ParseObject(false);
                    if (v != null) d[key] = v;
                }
                int p = Math.Min(data.Length, lx.Pos + 1), end = -1;
                int w = doc.GetInt(d, d.Has("W") ? "W" : "Width", 0), h = doc.GetInt(d, d.Has("H") ? "H" : "Height", 0);
                PdfBool mask = (d["IM"] ?? d["ImageMask"]) as PdfBool;
                bool isMask = mask != null && mask.Value;
                if (d["F"] == null && d["Filter"] == null)
                {
                    // Unfiltered data has a known size, which is safer than searching for EI.
                    PdfName cs = (d["CS"] ?? d["ColorSpace"]) as PdfName;
                    string csn = cs == null ? "G" : cs.Value;
                    int bpc = isMask ? 1 : doc.GetInt(d, d.Has("BPC") ? "BPC" : "BitsPerComponent", 8);
                    int comps = csn == "RGB" || csn == "DeviceRGB" ? 3 : csn == "CMYK" || csn == "DeviceCMYK" ? 4 : 1;
                    long size = ((long)w * bpc * comps + 7) / 8 * h;
                    if (p + size <= data.Length) end = FindEI((int)(p + size), true);
                }
                if (end < 0) end = FindEI(p, false);
                lx.Pos = end;
                int stop = end >= p + 2 && data[end - 1] == 'I' && data[end - 2] == 'E' ? end - 2 : end;
                if (stop > p && PdfLexer.IsWhite(data[stop - 1])) stop--;
                Add(new ShapeItem
                {
                    Kind = ShapeKind.Image,
                    Fill = true,
                    Quad = Quad.FromRect(new RectD(0, 0, 1, 1), gs.Ctm),
                    Opaque = !isMask && gs.OpaqueFill,
                    PixelWidth = w,
                    PixelHeight = h,
                    Image = new PdfStream(d, data, p, stop - p, 0, 0),
                    Inline = true,
                    Stencil = isMask
                }, s, end);
            }

            /// <summary>Offset after the EI that ends an inline image.</summary>
            private int FindEI(int p, bool near)
            {
                int limit = near ? Math.Min(data.Length, p + 16) : data.Length;
                for (int i = p; i + 1 < limit; i++)
                {
                    if (data[i] != 'E' || data[i + 1] != 'I') continue;
                    if (i > 0 && !near && !PdfLexer.IsWhite(data[i - 1])) continue;
                    if (i + 2 < data.Length && PdfLexer.IsRegular(data[i + 2])) continue;
                    // Binary data can contain " EI " by chance; real content that follows is plain text.
                    bool text = true;
                    for (int k = i + 2; k < Math.Min(data.Length, i + 14); k++)
                        if (data[k] > 126 || (data[k] < 32 && !PdfLexer.IsWhite(data[k]))) text = false;
                    if (text) return i + 2;
                }
                return near ? -1 : data.Length;
            }

            // ------------------------------------------------------------ text

            private void Follows(Follow f)
            {
                if (last != null) last.Follow = f;
                last = null;
            }

            private void NextLine(double tx, double ty)
            {
                Follows(Follow.Line);
                tm = tlm = Matrix.Translate(tx, ty) * tlm;
            }

            private void Show(char kind, int s, int e)
            {
                Follows(Follow.Pen);
                PdfObj arg = LastObj;
                PdfArray list = arg as PdfArray;
                PdfStr single = arg as PdfStr;
                if (list == null && single == null) return;
                if (gs.Font == null)
                {
                    Edit().Font = doc.FontFor(doc.FallbackFontDict);
                    if (gs.FontSize == 0) gs.FontSize = 1;
                }
                PdfFont font = gs.Font;
                double size = gs.FontSize, th = font.Vertical ? 1 : gs.Th, x = 0;
                List<Glyph> glyphs = new List<Glyph>();
                int n = list == null ? 1 : list.Count;
                for (int i = 0; i < n; i++)
                {
                    PdfObj o = list == null ? single : list[i];
                    PdfNum adj = o as PdfNum;
                    if (adj != null)
                    {
                        x += (font.Vertical ? adj.Value : -adj.Value * th) / 1000 * size;
                        continue;
                    }
                    PdfStr str = o as PdfStr;
                    if (str == null) continue;
                    int p = 0;
                    while (p < str.Bytes.Length)
                    {
                        FontChar ch = font.NextChar(str.Bytes, ref p);
                        double space = gs.Tc + (ch.Len == 1 && ch.Code == 32 ? gs.Tw : 0);
                        Glyph g = new Glyph { Char = ch, X = x };
                        if (font.Vertical)
                        {
                            g.W = -ch.AdvanceY * size;
                            g.Adv = g.W - space;
                        }
                        else
                        {
                            g.W = ch.Width * size * th;
                            g.Adv = g.W + space * th;
                        }
                        x += g.Adv;
                        glyphs.Add(g);
                    }
                }

                TextOp t = new TextOp
                {
                    Kind = kind,
                    Container = c,
                    Start = s,
                    End = e,
                    State = Capture(),
                    Tm = tm,
                    Tlm = tlm,
                    Glyphs = glyphs.ToArray(),
                    Advance = x,
                    Z = owner.z++,
                    Hidden = HiddenNow,
                    Frame = frame,
                    Follow = Follow.None,
                    WordSpace = gs.Tw,
                    CharSpace = gs.Tc,
                    Span = OpenSpan()
                };
                t.State.Font.SeeUsed(t.ToPage, t.State.Th);
                RectD b = RectD.Empty;
                for (int i = 0; i < t.Glyphs.Length; i++) b.Add(t.GlyphBox(i).Bounds);
                t.Bounds = b;
                model.Texts.Add(t);
                tm = t.Shift(x) * tm;
                last = t;
            }
        }
    }

    /// <summary>Approximate colour conversion; only used to show colours in the user interface.</summary>
    internal static class ColorSpaces
    {
        public static bool IsPattern(PdfDocument doc, PdfObj cs)
        {
            PdfName n = cs as PdfName;
            PdfArray a = cs as PdfArray;
            if (a != null) n = doc.Resolve(a[0]) as PdfName;
            return n != null && n.Value == "Pattern";
        }

        public static void ToRgb(PdfDocument doc, PdfObj cs, double[] v, out double r, out double g, out double b)
        {
            ToRgb(doc, cs, v, 0, out r, out g, out b);
        }

        private static void ToRgb(PdfDocument doc, PdfObj cs, double[] v, int depth, out double r, out double g, out double b)
        {
            r = g = b = 0;
            if (v.Length == 0 || depth > 6) return;
            PdfArray a = cs as PdfArray;
            PdfName n = (a != null ? doc.Resolve(a[0]) : cs) as PdfName;
            string name = n == null ? "" : n.Value;
            if (a != null && name == "Indexed")
            {
                byte[] table = null;
                PdfObj t = doc.Resolve(a[3]);
                if (t is PdfStr) table = ((PdfStr)t).Bytes;
                else if (t is PdfStream) table = doc.Decode((PdfStream)t);
                PdfObj bs = doc.Resolve(a[1]);
                int comps = Components(doc, bs), i = (int)v[0];
                if (table == null || i < 0 || (i + 1) * comps > table.Length) return;
                double[] c = new double[comps];
                for (int k = 0; k < comps; k++) c[k] = table[i * comps + k] / 255.0;
                ToRgb(doc, bs, c, depth + 1, out r, out g, out b);
                return;
            }
            if (a != null && (name == "Separation" || name == "DeviceN"))
            {
                double[] o = Tint(doc, doc.Resolve(a[3]), v);
                if (o != null) ToRgb(doc, doc.Resolve(a[2]), o, depth + 1, out r, out g, out b);
                else r = g = b = 1 - v[0];
                return;
            }
            if (name == "Lab")
            {
                r = g = b = v[0] / 100;
                return;
            }
            if (v.Length >= 4)
            {
                r = (1 - v[0]) * (1 - v[3]);
                g = (1 - v[1]) * (1 - v[3]);
                b = (1 - v[2]) * (1 - v[3]);
            }
            else if (v.Length == 3)
            {
                r = v[0];
                g = v[1];
                b = v[2];
            }
            else r = g = b = v[0];
        }

        private static int Components(PdfDocument doc, PdfObj cs)
        {
            PdfArray a = cs as PdfArray;
            PdfName n = (a != null ? doc.Resolve(a[0]) : cs) as PdfName;
            switch (n == null ? "" : n.Value)
            {
                case "DeviceGray":
                case "CalGray":
                case "G":
                case "Separation":
                    return 1;
                case "DeviceCMYK":
                case "CMYK":
                    return 4;
                case "ICCBased":
                    PdfStream s = doc.Resolve(a[1]) as PdfStream;
                    return s == null ? 3 : doc.GetInt(s.Dict, "N", 3);
                case "DeviceN":
                    PdfArray names = doc.Resolve(a[1]) as PdfArray;
                    return names == null ? 1 : names.Count;
            }
            return 3;
        }

        /// <summary>Tint transform for the function types used in practice; null when it cannot be evaluated.</summary>
        private static double[] Tint(PdfDocument doc, PdfObj f, double[] v)
        {
            PdfStream s = f as PdfStream;
            PdfDict d = s != null ? s.Dict : f as PdfDict;
            if (d == null || v.Length != 1) return null;
            int type = doc.GetInt(d, "FunctionType", -1);
            double x = Math.Max(0, Math.Min(1, v[0]));
            if (type == 2)
            {
                PdfArray c1 = doc.GetArray(d, "C1");
                int n = c1 == null ? 1 : c1.Count;
                double[] a = doc.GetNums(d, "C0", n) ?? new double[n], b = doc.GetNums(d, "C1", n) ?? new double[] { 1 }, r = new double[n];
                double p = Math.Pow(x, doc.GetNum(d, "N", 1));
                for (int i = 0; i < n; i++) r[i] = a[i] + p * (b[i] - a[i]);
                return r;
            }
            if (type == 0 && s != null && doc.GetInt(d, "BitsPerSample", 8) == 8)
            {
                PdfArray range = doc.GetArray(d, "Range");
                double[] size = doc.GetNums(d, "Size", 1);
                if (range == null || size == null) return null;
                int n = range.Count / 2, i = (int)Math.Round(x * (size[0] - 1));
                double[] lim = doc.GetNums(d, "Range", n * 2), r = new double[n];
                byte[] t = doc.Decode(s);
                if (lim == null || (i + 1) * n > t.Length) return null;
                for (int k = 0; k < n; k++) r[k] = lim[k * 2] + t[i * n + k] / 255.0 * (lim[k * 2 + 1] - lim[k * 2]);
                return r;
            }
            return null;
        }
    }

    /// <summary>Marks glyphs hidden by opaque shapes painted after them.</summary>
    internal static class Coverage
    {
        private const int Cells = 24;

        public static void Mark(PageModel m)
        {
            RectD box = m.Page.Box;
            List<ShapeItem>[] grid = new List<ShapeItem>[Cells * Cells];
            bool any = false;
            foreach (ShapeItem s in m.Shapes)
            {
                if (!s.Opaque || s.Hidden || s.Bounds.Width < 1.5 || s.Bounds.Height < 1.5) continue;
                int x0, y0, x1, y1;
                Cell(box, s.Bounds, out x0, out y0, out x1, out y1);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = y * Cells + x;
                        if (grid[i] == null) grid[i] = new List<ShapeItem>();
                        grid[i].Add(s);
                    }
                any = true;
            }
            if (!any) return;
            foreach (TextOp t in m.Texts)
            {
                if (t.Hidden) continue;
                for (int i = 0; i < t.Glyphs.Length; i++)
                {
                    PointD c = t.GlyphBox(i).Center;
                    int x0, y0, x1, y1;
                    Cell(box, new RectD(c.X, c.Y, c.X, c.Y), out x0, out y0, out x1, out y1);
                    List<ShapeItem> list = grid[y0 * Cells + x0];
                    if (list == null) continue;
                    for (int k = list.Count - 1; k >= 0 && list[k].Z > t.Z; k--)
                        if (list[k].Covers(c))
                        {
                            t.Glyphs[i].Covered = true;
                            break;
                        }
                }
            }
        }

        private static void Cell(RectD box, RectD r, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = Index((r.X0 - box.X0) / box.Width);
            x1 = Index((r.X1 - box.X0) / box.Width);
            y0 = Index((r.Y0 - box.Y0) / box.Height);
            y1 = Index((r.Y1 - box.Y0) / box.Height);
        }

        private static int Index(double f) { return Math.Max(0, Math.Min(Cells - 1, (int)(f * Cells))); }
    }
}
