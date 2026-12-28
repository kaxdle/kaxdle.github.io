using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>Outcome of an edit: what changed, what the user should know, and where the edited text went.</summary>
    public sealed class EditResult
    {
        private struct Range
        {
            public string Path;
            public int From, To;
        }

        public ChangeSet Changes;
        public readonly List<string> Notes = new List<string>();

        /// <summary>Where the edited text starts now, in page space.</summary>
        internal PointD At;
        private readonly List<Range> ranges = new List<Range>();

        internal void Mark(string path, int from, int to) { ranges.Add(new Range { Path = path, From = from, To = to }); }

        /// <summary>Finds the edited line again after the page was parsed anew.</summary>
        public TextLine FindLine(PageModel m)
        {
            TextLine best = null;
            double nearest = double.MaxValue;
            foreach (TextLine l in m.Lines)
            {
                // One operator can hold several columns, so being in range is not enough.
                if (!l.Glyphs.Exists(InRange)) continue;
                double s = Math.Max(l.Start, Math.Min(l.End, (At - l.Origin).Dot(l.U))), dist = (l.At(s, 0) - At).Length;
                if (dist >= nearest) continue;
                nearest = dist;
                best = l;
            }
            return best;
        }

        /// <summary>Forms that were made only to hold what was changed.</summary>
        internal int Wraps;

        /// <summary>Pictures and forms that the page does not show any more: the names that they had, and their numbers in the file.</summary>
        internal readonly List<KeyValuePair<string, int>> Taken = new List<KeyValuePair<string, int>>();

        /// <summary>Finds the changed shape again; null when nothing is left of it, or when it is an annotation.</summary>
        public ShapeItem FindShape(PageModel m)
        {
            // Whatever holds other things comes before them.
            int skip = Wraps;
            return ranges.Count == 0 ? null : m.Shapes.Find(delegate(ShapeItem s) { return InRange(s) && skip-- <= 0; });
        }

        private bool InRange(LineGlyph g) { return InRange(g.Op); }

        private bool InRange(PageItem it)
        {
            int at = it.Start;
            for (Container c = it.Container; ; at = c.DoStart, c = c.Parent)
            {
                foreach (Range r in ranges)
                    if (at >= r.From && at < r.To && c.Path == r.Path) return true;
                if (c.Kind != ContainerKind.Form) return false;
            }
        }
    }

    /// <summary>
    /// Changes page content by replacing only the bytes of the operators involved. Everything else in
    /// the content stream stays untouched, so an edited text keeps its place in the paint order:
    /// text under an overlay is still under it afterwards.
    /// </summary>
    public sealed class PageEditor
    {
        /// <summary>
        /// How far, in points, something may stick out of a clip before that counts as cut off. The place that letters take is
        /// only roughly known, but the line around a frame is easily lost.
        /// </summary>
        private const double Slack = 0.75, Fine = 0.05;

        private struct Splice
        {
            public int Start, End;
            public byte[] With;

            /// <summary>Contains the text the user is working on.</summary>
            public bool Mark;
        }

        /// <summary>How the edited glyphs of one line differ from the operator's own state.</summary>
        private sealed class Look
        {
            public Matrix Move = Matrix.Identity;
            public int Color = -1;
            public double Alpha = -1, Squeeze = 1;
            public bool ToFront;

            /// <summary>Paint text that normally leaves no mark, such as the words behind a scan.</summary>
            public bool Reveal;

            /// <summary>Where the whole line was and will be, and the first of its operators to be painted. They stay or leave a clip together.</summary>
            public RectD Before = RectD.Empty, After = RectD.Empty;
            public int Z = int.MaxValue;
        }

        private struct Show
        {
            /// <summary>Start in the operator's text space, along the writing direction.</summary>
            public double X;
            public FontChar Char;
            public DocFont Own;
            public EmbeddedFont Font;
            public int Gid;

            /// <summary>Null for glyphs that stay as they were.</summary>
            public Look Look;
        }

        /// <summary>New contents of one text operator.</summary>
        private sealed class Plan
        {
            public TextOp Op;
            public bool[] Taken;
            public readonly List<Show> Added = new List<Show>();
            public bool Mark;
        }

        /// <summary>Pending changes to one content stream.</summary>
        private sealed class Draft
        {
            public Container Container;
            public readonly List<Splice> Splices = new List<Splice>();
            public readonly ByteWriter Tail = new ByteWriter();
            public bool MarkTail;
            public PdfDict Resources;
            public RectD? Box;

            /// <summary>The box grew for something at the end only; everything else stays cropped as it was.</summary>
            public bool KeepCrop;

            /// <summary>The box grew for something that stays in its place, which the old crop would cut off.</summary>
            public bool Grown;

            /// <summary>Like the tail, but for what the surroundings of the form would cut off; it goes into a form of its own.</summary>
            public readonly ByteWriter Away = new ByteWriter();
            public RectD AwayArea = RectD.Empty;
            public bool MarkAway;

            /// <summary>Forms that need the resources of this content.</summary>
            public readonly List<PdfStream> Lent = new List<PdfStream>();

            /// <summary>Pictures and forms that were taken out, by name, and all names that the new content needs.</summary>
            public readonly Dictionary<string, int> Gone = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly HashSet<string> Needed = new HashSet<string>(StringComparer.Ordinal);
        }

        /// <summary>Where something goes that would be cut off in its old place.</summary>
        private sealed class Spot
        {
            public Draft Into;
            public Matrix Ctm;

            /// <summary>Behind this q/Q pair; null for the end of the content.</summary>
            public SaveFrame After;

            /// <summary>Out of the form altogether.</summary>
            public bool Out;
        }

        private readonly PdfDocument doc;
        private readonly PageModel model;
        private readonly FontLibrary library;
        private readonly EmbeddedFonts embedded;
        private readonly Pictures pictures;
        private readonly Dictionary<Container, Draft> drafts = new Dictionary<Container, Draft>();
        private readonly Dictionary<TextOp, Plan> plans = new Dictionary<TextOp, Plan>();
        private readonly List<TextOp> planOrder = new List<TextOp>();
        private readonly HashSet<EmbeddedFont> usedFonts = new HashSet<EmbeddedFont>();
        private readonly Dictionary<TextLine, string> newTexts = new Dictionary<TextLine, string>();
        private readonly SortedDictionary<int, PdfDict> annotations = new SortedDictionary<int, PdfDict>();
        private readonly HashSet<int> removedAnnotations = new HashSet<int>();
        private readonly Dictionary<int, PdfDict> others = new Dictionary<int, PdfDict>();
        private readonly Dictionary<int, PdfObj> added = new Dictionary<int, PdfObj>();
        private readonly EditResult result = new EditResult();
        private PdfDict pageDict;

        public PageEditor(PageModel model, FontLibrary library, EmbeddedFonts embedded, Pictures pictures = null)
        {
            this.model = model;
            this.library = library;
            this.embedded = embedded;
            this.pictures = pictures;
            doc = model.Doc;
        }

        // ---------------------------------------------------------------- text

        /// <summary>Applies a change to a line and to copies of it drawn in the same place (fake bold, shadow).</summary>
        public void ChangeLine(TextLine line, LineChange change)
        {
            Edge keep = change.Keep == Edge.Auto ? Alignment.Guess(model, line) : change.Keep;
            double from, to;
            if (!line.Ink(out from, out to)) from = to = line.Start;
            PointD anchor = line.At(keep == Edge.Center ? (from + to) / 2 : keep == Edge.End ? to : from, 0);
            Matrix move = change.Scale == 1 ? change.Move : Matrix.ScaleAt(change.Scale, anchor) * change.Move;
            result.At = move.Apply(anchor);
            foreach (TextLine l in WithTwins(line))
            {
                LineLayout layout = new LineLayout(model, l, change, keep, library, embedded, result.Notes);
                Look look = new Look { Move = move, Color = change.Color, Alpha = change.Alpha, Squeeze = layout.Squeeze, ToFront = change.ToFront };
                Take(l);
                foreach (Placed p in layout.Glyphs)
                {
                    LineGlyph r = Reference(l, p.Op);
                    if (p.Font != null) usedFonts.Add(p.Font);
                    Plan plan = PlanFor(p.Op);
                    plan.Mark = l == line;
                    plan.Added.Add(new Show { X = p.Op.Glyphs[r.Index].X + (p.S - r.S0) / LineLayout.UnitScale(p.Op), Char = p.Char, Own = p.Own, Font = p.Font, Gid = p.Gid, Look = look });
                }
                if (change.Text != null) newTexts[l] = LineLayout.Clean(change.Text);
            }
        }

        public void DeleteLine(TextLine line)
        {
            foreach (TextLine l in WithTwins(line))
            {
                Take(l);
                newTexts[l] = "";
            }
        }

        /// <summary>Removes every glyph whose centre satisfies the test; returns how many there were.</summary>
        public int EraseText(Predicate<PointD> inside)
        {
            int n = 0;
            foreach (TextOp t in model.Texts)
                for (int i = 0; i < t.Glyphs.Length; i++)
                {
                    if (!inside(t.GlyphBox(i).Center)) continue;
                    PlanFor(t).Taken[i] = true;
                    n++;
                }
            return n;
        }

        /// <summary>Adds lines of text on top of the page. <paramref name="at"/> is the start of the first baseline.</summary>
        public void AddText(PointD at, double angle, string text, FontFace face, double size, int color, double alpha, double lineHeight)
        {
            result.At = at;
            Draft d = DraftFor(model.Root);
            ByteWriter w = d.Tail;
            double r = angle * Math.PI / 180, cos = Math.Cos(r), sin = Math.Sin(r), drop = 0;
            w.Raw("q ");
            if (alpha >= 0 && alpha < 1) w.Name(AddResource(d, "ExtGState", Opacity(alpha, alpha), "SPg")).Raw(" gs ");
            Rgb(w, color, true, false);
            w.Raw("BT ");
            foreach (string raw in text.Replace("\r", "").Split('\n'))
            {
                string s = LineLayout.Clean(raw);
                FontFace f = face;
                if (!f.Has(s))
                {
                    f = library.FindGeneric(face.Fixed, face.Serif, face.Bold, face.Italic, s) ?? face;
                    result.Notes.Add(f == face ? face + " thiếu một số ký tự, các ký tự đó bị bỏ qua" : face + " thiếu ký tự, dòng “" + s + "” dùng " + f);
                }
                EmbeddedFont font = embedded.Get(f);
                usedFonts.Add(font);
                List<byte> codes = new List<byte>();
                foreach (string ch in LineLayout.Characters(s))
                {
                    int g = font.Glyph(ch);
                    if (g == 0) continue;
                    embedded.Use(font, g, ch);
                    codes.Add((byte)(g >> 8));
                    codes.Add((byte)g);
                }
                if (codes.Count > 0)
                {
                    PointD o = at + new PointD(sin, -cos) * drop;
                    w.Name(FontName(d, font)).Byte(' ').Num(size).Raw(" Tf ").Mat(new Matrix(cos, sin, -sin, cos, o.X, o.Y)).Raw(" Tm ").Str(codes.ToArray(), true).Raw(" Tj ");
                }
                drop += size * lineHeight;
            }
            w.Raw("ET Q\n");
            d.MarkTail = true;
        }

        private static IEnumerable<TextLine> WithTwins(TextLine line)
        {
            yield return line;
            foreach (TextLine t in line.Twins) yield return t;
        }

        private Plan PlanFor(TextOp t)
        {
            Plan p;
            if (plans.TryGetValue(t, out p)) return p;
            plans[t] = p = new Plan { Op = t, Taken = new bool[t.Glyphs.Length] };
            planOrder.Add(t);
            return p;
        }

        private void Take(TextLine l)
        {
            foreach (LineGlyph g in l.Glyphs) PlanFor(g.Op).Taken[g.Index] = true;
        }

        private static LineGlyph Reference(TextLine l, TextOp t)
        {
            foreach (LineGlyph g in l.Glyphs)
                if (g.Op == t) return g;
            throw new InvalidOperationException("Toán tử không thuộc dòng này");
        }

        /// <summary>Rewrites every text operator without changing anything; used to test the rewriting itself.</summary>
        internal void RewriteAll(bool placeEach, int color, bool toFront, Predicate<TextOp> which)
        {
            Look look = new Look { Move = placeEach ? Matrix.Translate(1e-6, 0) : Matrix.Identity, Color = color, ToFront = toFront };
            foreach (TextOp t in model.Texts)
            {
                Plan p = PlanFor(t);
                if (!which(t)) continue;
                for (int i = 0; i < t.Glyphs.Length; i++)
                {
                    p.Taken[i] = true;
                    p.Added.Add(new Show { X = t.Glyphs[i].X, Char = t.Glyphs[i].Char, Look = look });
                }
            }
        }

        /// <summary>
        /// A file with nothing but the text of a page, to lay over a faded picture of the page. Text that lies
        /// under something, and text that is never painted at all, get a colour of their own. Letters that are nothing
        /// but boxes only mark their place, or they would hide what can be read there.
        /// </summary>
        public static byte[] TextOnly(PageModel m, int covered, int invisible)
        {
            PageEditor e = new PageEditor(m, null, null);
            Draft d = e.DraftFor(m.Root);
            const double Faint = 0.2;
            Look plain = new Look { ToFront = true }, under = new Look { ToFront = true, Color = covered, Alpha = 1 }, unseen = new Look { Reveal = true, Color = invisible, Alpha = 1 };
            Look underBox = new Look { ToFront = true, Color = covered, Alpha = Faint }, unseenBox = new Look { Reveal = true, Color = invisible, Alpha = Faint };
            ByteWriter hidden = new ByteWriter();
            Dictionary<PdfFont, bool> known = new Dictionary<PdfFont, bool>();
            foreach (TextOp t in m.Texts)
            {
                bool ghost = t.State.Tr == 3 || t.State.Tr == 7, boxes;
                if (!known.TryGetValue(t.State.Font, out boxes)) known[t.State.Font] = boxes = t.State.Font.HasOnlyBoxes(m.Texts);
                for (int i = 0; i < t.Glyphs.Length && !t.Hidden;)
                {
                    bool c = t.Glyphs[i].Covered;
                    Look look = ghost ? (boxes ? unseenBox : unseen) : !c ? plain : boxes ? underBox : under;
                    List<Show> part = new List<Show>();
                    for (; i < t.Glyphs.Length && t.Glyphs[i].Covered == c; i++) part.Add(new Show { X = t.Glyphs[i].X, Char = t.Glyphs[i].Char, Look = look });
                    // What someone turns this view on for goes on top of everything else.
                    e.Standalone(!ghost && c ? hidden : d.Tail, d, t, part, look, m.Root.StartCtm);
                }
            }
            d.Tail.Bytes(hidden.Buffer, 0, hidden.Length);
            PdfDict r = (d.Resources ?? m.Root.Resources).Clone();
            r["XObject"] = null;
            return PdfWriter.BuildPage(m.Doc, m.Page, d.Tail.ToArray(), r);
        }

        // ---------------------------------------------------------------- shapes

        public void DeleteShape(ShapeItem s)
        {
            if (s.Kind == ShapeKind.Annotation)
            {
                removedAnnotations.Add(s.Content.AnnotIndex);
                return;
            }
            Draft d = DraftFor(s.Container);
            TakeOut(d, s.Name);
            Cut(d, s.Start, s.End, Remainder(s), false);
        }

        /// <summary>What has to stay when a shape is taken away: its path may also be the clip for what follows.</summary>
        private static byte[] Remainder(ShapeItem s)
        {
            if (!s.HasClip && !s.Mixed) return new byte[0];
            byte[] data = s.Container.Data;
            return new ByteWriter().Bytes(data, s.Start, PdfLexer.KeywordStart(data, s.End) - s.Start).Raw(" n").ToArray();
        }

        private static readonly string[] PathOps = { "m", "l", "c", "v", "y", "h", "re" };
        private static readonly int[] PathNumbers = { 2, 2, 6, 4, 4, 0, 4 };

        /// <summary>The operators that build and paint a path, without anything that was mixed in.</summary>
        /// <param name="turn">Changes the points of the path itself.</param>
        private static byte[] PathOnly(ShapeItem s, Matrix turn)
        {
            byte[] data = s.Container.Data;
            int paint = PdfLexer.KeywordStart(data, s.End), from = s.Start;
            bool same = turn.IsIdentity;
            ByteWriter w = new ByteWriter();
            List<double> n = new List<double>();
            PdfLexer lx = new PdfLexer(data, s.Start, paint);
            while (lx.Next() != Tok.Eof)
            {
                if (lx.Type == Tok.Num) n.Add(lx.Num);
                if (lx.Type != Tok.Keyword) continue;
                int op = Array.FindIndex(PathOps, lx.IsKeyword);
                if (op >= 0 && same) w.Bytes(data, from, lx.Pos - from).Byte(' ');
                else if (op >= 0) Point(w, turn, op, n);
                from = lx.Pos;
                n.Clear();
            }
            return w.Bytes(data, paint, s.End - paint).ToArray();
        }

        private static void Point(ByteWriter w, Matrix m, int op, List<double> n)
        {
            // Missing numbers count as zero, as everywhere.
            int count = PathNumbers[op];
            n.InsertRange(0, new double[Math.Max(0, count - n.Count)]);
            n.RemoveRange(0, n.Count - count);
            if (PathOps[op] == "re")
            {
                double x = n[0], y = n[1], wide = n[2], high = n[3];
                PointD[] p = { m.Apply(x, y), m.Apply(x + wide, y), m.Apply(x + wide, y + high), m.Apply(x, y + high) };
                if (m.B == 0 && m.C == 0) w.Num(p[0].X).Byte(' ').Num(p[0].Y).Byte(' ').Num(p[2].X - p[0].X).Byte(' ').Num(p[2].Y - p[0].Y).Raw(" re ");
                else
                {
                    for (int i = 0; i < 4; i++) w.Num(p[i].X).Byte(' ').Num(p[i].Y).Raw(i == 0 ? " m " : " l ");
                    w.Raw("h ");
                }
                return;
            }
            for (int i = 0; i < count; i += 2)
            {
                PointD p = m.Apply(n[i], n[i + 1]);
                w.Num(p.X).Byte(' ').Num(p.Y).Byte(' ');
            }
            w.Raw(PathOps[op]).Byte(' ');
        }

        /// <summary>
        /// How much thicker a line becomes when its shape is stretched. Everything grows together when the whole shape does;
        /// a frame that only becomes wider keeps its line as it is, and so does a rule that only becomes longer.
        /// </summary>
        internal static double Thicker(ShapeItem s, Matrix move)
        {
            double most, least;
            PointD along;
            if (s.IsStraight(out along))
            {
                PointD across = move.ApplyVector(-along.Y, along.X);
                along = move.ApplyVector(along.X, along.Y);
                if (Math.Abs(across.Dot(along)) <= 1e-6 * across.Length * along.Length) return across.Length;
            }
            move.Factors(out most, out least);
            return least > 1 ? least : most < 1 ? most : 1;
        }

        private static bool IsUneven(Matrix move)
        {
            double most, least;
            move.Factors(out most, out least);
            return most - least > 1e-6 * most && least > 1e-6;
        }

        /// <summary>Moves, stretches, recolours or fades something that is not text, or puts another picture in its place.</summary>
        public void ChangeShape(ShapeItem s, LineChange change)
        {
            if (s.Kind == ShapeKind.Annotation)
            {
                MoveAnnotation(s.Content.AnnotIndex, change.Move);
                return;
            }
            Draft d = DraftFor(s.Container);
            byte[] data = s.Container.Data;
            GState state = s.State;
            Matrix move = change.Move, back, inv;
            bool flat = !state.Ctm.TryInvert(out back), other = change.Picture != null && s.Kind == ShapeKind.Image && !flat;
            if (flat) move = Matrix.Identity;
            double thicker = Thicker(s, move), half = s.Kind == ShapeKind.Path && s.Stroke ? state.LineWidth * Math.Sqrt(Math.Abs(state.Ctm.Det)) / 2 : 0;
            RectD all = s.Kind == ShapeKind.Shading ? RectD.Infinite : s.Quad.Bounds.Inflate(half), around = Around(s.Container), seen = all.Intersect(state.OwnClip).Intersect(around);
            bool goes = !move.IsIdentity, odd = state.Clips != null && !state.Clips.Plain, outside = !around.Inflate(0.01).Contains(all), cropped = odd || outside || !state.OwnClip.Inflate(0.01).Contains(all);
            // The crop was made for this one thing, which may well fill it completely.
            bool tight = odd && seen.Contains(state.OwnClip.Inflate(-1));

            // From the space that the new operators are written for to the page.
            Matrix to = state.Ctm * move;
            ByteWriter body = new ByteWriter();
            if (change.Alpha >= 0) body.Name(AddResource(d, "ExtGState", Opacity(change.Alpha, change.Alpha), "SPg")).Raw(" gs ");
            if (change.Color >= 0) Rgb(body, change.Color, s.Fill, s.Stroke);
            if (other)
            {
                if (!change.SamePlace)
                {
                    to = change.Place ?? change.Picture.Into(s.Grip, model.Page.Rotate, tight) * move;
                    // Such a mask is the outline of the old picture.
                    if (state.SoftMask) body.Name(AddResource(d, "ExtGState", new PdfDict().With("Type", new PdfName("ExtGState")).With("SMask", new PdfName("None")), "SPg")).Raw(" gs ");
                }
                TakeOut(d, s.Name);
                body.Name(AddResource(d, "XObject", pictures.Put(change.Picture, s.Image.Dict["OC"], added), "SPx")).Raw(" Do");
            }
            else if (s.Kind == ShapeKind.Form && change.Alpha >= 0 && !s.Content.Stream.Dict.Has("Group"))
            {
                // Only a transparency group fades as a whole; loose contents may set their own opacity.
                PdfStream f = s.Content.Stream;
                PdfDict group = new PdfDict().With("S", new PdfName("Transparency"));
                int copy = doc.NewNum();
                added[copy] = new PdfStream(f.Dict.Clone().With("Group", group), f.Buf, f.Off, f.Len, f.CryptNum, f.CryptGen);
                TakeOut(d, s.Name);
                body.Name(AddResource(d, "XObject", new PdfRef(copy, 0), "SPx")).Raw(" Do");
            }
            else if (s.Mixed || (s.Kind == ShapeKind.Path && s.Stroke && IsUneven(move)))
            {
                Matrix points = Matrix.Identity, pen = new Matrix(thicker, 0, 0, thicker, 0, 0);
                if (s.Stroke && IsUneven(move) && (s.PathCtm * pen).TryInvert(out inv))
                {
                    points = s.PathCtm * move * inv;
                    to = state.Ctm * pen;
                }
                if (s.Mixed && !flat) Transform(body, s.PathCtm * back);
                body.Bytes(PathOnly(s, points));
            }
            else body.Bytes(data, s.Start, s.End - s.Start);

            Spot spot = null;
            if (goes)
            {
                Quad target = s.Kind == ShapeKind.Shading ? Quad.FromRect(s.Bounds, move) : cropped ? Quad.FromRect(seen, move) : other ? Quad.FromRect(new RectD(0, 0, 1, 1), to) : s.Quad.Transform(move);
                if (half > 0)
                {
                    double most, least;
                    move.Factors(out most, out least);
                    target = target.Grow(half * Math.Max(0, cropped ? thicker - least : thicker));
                }
                spot = FindSpot(s.Container, s, s.Z, tight, seen, target.Bounds, new[] { target });
            }
            if (!(spot == null ? state.Ctm : spot.Ctm).TryInvert(out inv))
            {
                spot = null;
                inv = back;
            }
            ByteWriter w = new ByteWriter();
            // What was mixed into the path sets the state for the path itself, a clip only for what follows.
            if (s.Mixed && spot == null) w.Bytes(Remainder(s)).Byte(' ');
            w.Raw(spot == null ? "q " : "\nq ");
            Matrix undo;
            if (goes && cropped && move.TryInvert(out undo))
            {
                // A cropped picture moves together with its crop.
                Transform(w, move * inv);
                if (outside) Box(w, around.Intersect(seen.Inflate(1 + 10 * half)));
                CopyClips(w, data, state.Clips);
                Transform(w, to * undo);
            }
            else if (!flat) Transform(w, to * inv);
            if (spot != null) CopyState(w, data, state, true);
            w.Bytes(body.Buffer, 0, body.Length).Raw(spot == null ? " Q " : " Q\n");
            if (spot == null)
            {
                if (!s.Mixed) w.Bytes(Remainder(s));
                Cut(d, s.Start, s.End, w.ToArray(), true);
                return;
            }
            Cut(d, s.Start, s.End, Remainder(s), false);
            Put(spot, w, true);
        }

        /// <summary>Paints a filled shape on top of the page.</summary>
        public void AddCover(Quad q, int color)
        {
            ByteWriter w = DraftFor(model.Root).Tail;
            w.Raw("q ");
            Rgb(w, color, true, false);
            for (int i = 0; i < 4; i++) w.Num(q[i].X).Byte(' ').Num(q[i].Y).Raw(i == 0 ? " m " : " l ");
            w.Raw("h f Q\n");
        }

        // ---------------------------------------------------------------- finding room

        /// <summary>
        /// Where an item has to go because its new position would be cut off, typically by the crop of a spreadsheet cell.
        /// Null when staying in place is right.
        /// </summary>
        /// <param name="takesCrop">The crop moves along with the item, so it has to leave that in any case.</param>
        /// <param name="area">What it is going to cover, to make room for it.</param>
        /// <param name="z">Where it is in the paint order.</param>
        private Spot FindSpot(Container c, PageItem item, int z, bool takesCrop, RectD before, RectD after, IEnumerable<Quad> area)
        {
            GState s = item.State;
            RectD all = after;
            double slack = item is TextOp ? Slack : Fine;
            // Nobody sees what lies beside the page.
            after = after.Intersect(model.Page.Box.Inflate(slack - Slack));
            // What was cut off before the edit may stay so, as long as it does not get worse.
            bool worse = !after.IsEmpty && !before.Inflate(slack).Contains(after);
            if (!worse && !takesCrop) return null;
            Spot p = new Spot { Into = DraftFor(c), Ctm = c.StartCtm };
            if (worse && IsCropped(c, after, slack))
            {
                p.Out = true;
                p.Into.AwayArea.Add(all);
                return p;
            }
            bool leaves = worse && LeavesCrop(c, item, z, after, slack);
            if (worse) GrowBoxes(c, area, slack, leaves ? c : null);
            if (leaves) return p;
            if (!takesCrop && s.OwnClip.Inflate(slack).Contains(after)) return null;
            for (SaveFrame f = item.Frame; f != null; f = f.Outer)
            {
                if (f.End < 0 || (takesCrop && f.Saved.Clips == s.Clips) || !f.Saved.OwnClip.Inflate(slack).Contains(after)) continue;
                p.After = f;
                p.Ctm = f.Saved.Ctm;
                break;
            }
            return p;
        }

        /// <summary>What crops everything in a form from outside, apart from the edge of the page.</summary>
        private static RectD Around(Container c)
        {
            RectD r = RectD.Infinite;
            for (; c.Kind != ContainerKind.Page; c = c.Parent)
            {
                if (c.HasBox) r = r.Intersect(Quad.FromRect(c.Box, c.StartCtm).Bounds);
                if (c.Kind == ContainerKind.Annotation) break;
                r = r.Intersect(c.Outer.OwnClip);
            }
            return r;
        }

        private static void Box(ByteWriter w, RectD r)
        {
            w.Num(r.X0).Byte(' ').Num(r.Y0).Byte(' ').Num(r.Width).Byte(' ').Num(r.Height).Raw(" re W n ");
        }

        /// <summary>The form, or one that it is part of, is drawn within a crop that is too small.</summary>
        private static bool IsCropped(Container c, RectD after, double slack)
        {
            for (; c.Kind == ContainerKind.Form; c = c.Parent)
                if (!c.Outer.OwnClip.Inflate(slack).Contains(after)) return true;
            return false;
        }

        /// <summary>Adds finished operators where there is room for them.</summary>
        private static void Put(Spot p, ByteWriter w, bool mark)
        {
            if (p.After != null)
            {
                Cut(p.Into, p.After.End, p.After.End, w.ToArray(), mark);
                return;
            }
            (p.Out ? p.Into.Away : p.Into.Tail).Bytes(w.Buffer, 0, w.Length);
            if (p.Out) p.Into.MarkAway |= mark;
            else p.Into.MarkTail |= mark;
        }

        /// <summary>Puts what the surroundings of a form would cut off into a form of its own, which is drawn the same way but behind them.</summary>
        private void MoveOut(Draft d)
        {
            Container c = d.Container;
            Matrix inv;
            if (d.Away.Length == 0) return;
            ShapeItem use = model.Shapes.Find(delegate(ShapeItem x) { return x.Content == c; });
            RectD area = d.AwayArea.Inflate(2 + 0.3 * Math.Min(d.AwayArea.Width, d.AwayArea.Height));
            PdfDict f = c.Stream.Dict.Clone();
            foreach (string k in new[] { "Filter", "F", "DecodeParms", "DP", "Length", "StructParents", "StructParent" }) f[k] = null;
            RectD box = c.StartCtm.TryInvert(out inv) ? Quad.FromRect(area, inv).Bounds : c.Box;
            f["BBox"] = PdfArray.Of(box.X0, box.Y0, box.X1, box.Y1);
            PdfStream form = new PdfStream(f, d.Away.ToArray());
            int num = doc.NewNum();
            added[num] = form;
            d.Lent.Add(form);
            if (d.MarkAway) result.Wraps++;

            Spot p = FindSpot(use.Container, use, use.Z, false, RectD.Empty, d.AwayArea, new[] { Quad.FromRect(area, Matrix.Identity) }) ?? new Spot { Into = DraftFor(use.Container), Ctm = use.Container.StartCtm };
            if (!p.Ctm.TryInvert(out inv)) inv = Matrix.Identity;
            ByteWriter w = new ByteWriter().Raw("\nq ");
            Transform(w, use.State.Ctm * inv);
            CopyState(w, use.Container.Data, use.State, true);
            Put(p, w.Name(AddResource(p.Into, "XObject", new PdfRef(num, 0), "SPx")).Raw(" Do Q\n"), d.MarkAway);
        }

        /// <summary>Those of the resources that some content names.</summary>
        private PdfDict Named(PdfDict resources, PdfStream content)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            PdfLexer lx = new PdfLexer(content.Buf, content.Off, content.Off + content.Len);
            while (lx.Next() != Tok.Eof)
                if (lx.Type == Tok.Name) names.Add(lx.Text);
            PdfDict r = new PdfDict();
            foreach (KeyValuePair<string, PdfObj> kv in resources.Map)
            {
                PdfDict all = doc.Resolve(kv.Value) as PdfDict, some = new PdfDict();
                if (all == null) continue;
                foreach (KeyValuePair<string, PdfObj> x in all.Map)
                    if (names.Contains(x.Key)) some[x.Key] = x.Value;
                if (some.Map.Count > 0) r[kv.Key] = some;
            }
            return r;
        }

        /// <summary>Forms and annotations cannot paint outside their box, so the box grows with the text.</summary>
        /// <param name="last">Where it is going to be painted after everything else, if anywhere.</param>
        private void GrowBoxes(Container c, IEnumerable<Quad> areas, double slack, Container last)
        {
            for (; c.Kind != ContainerKind.Page; c = c.Parent)
            {
                Matrix inv;
                if (c.HasBox && c.StartCtm.TryInvert(out inv))
                {
                    RectD need = c.Box;
                    foreach (Quad q in areas) need.Add(q.Transform(inv).Bounds);
                    if (!c.Box.Inflate(slack * Math.Sqrt(Math.Abs(inv.Det))).Contains(need))
                    {
                        Draft d = DraftFor(c);
                        if (d.Box != null) need.Add(d.Box.Value);
                        d.Box = need;
                        d.Grown |= c != last;
                    }
                }
                if (c.Kind == ContainerKind.Annotation) return;
            }
        }

        /// <summary>
        /// Tells whether an item that outgrows the box of its form has to be painted after the rest of the
        /// form: growing the box alone would also uncover parts of other things that it crops.
        /// </summary>
        private bool LeavesCrop(Container c, PageItem item, int z, RectD after, double slack)
        {
            if (after.IsEmpty || !c.HasBox || c.Kind == ContainerKind.Page) return false;
            RectD box = Quad.FromRect(c.Box, c.StartCtm).Bounds;
            if (box.Inflate(slack).Contains(after)) return false;
            bool crops = false;
            ShapeItem own = item as ShapeItem;
            Container inside = own == null ? null : own.Content;
            foreach (ShapeItem s in model.Shapes)
            {
                if (s == item || !Within(s.Container, c) || Within(s.Container, inside)) continue;
                // Being over or under a thin line hardly matters; anything filled does.
                if (s.Z > z && (s.Fill || s.Kind != ShapeKind.Path) && s.Bounds.Overlaps(after)) return false;
                crops |= s.Kind == ShapeKind.Shading || !box.Inflate(0.01).Contains(s.Extent);
            }
            foreach (TextOp t in model.Texts)
            {
                if (t == item || plans.ContainsKey(t) || !Within(t.Container, c) || Within(t.Container, inside)) continue;
                if (t.Z > z && t.Bounds.Overlaps(after)) return false;
                crops |= !box.Inflate(0.01).Contains(t.Bounds);
            }
            if (crops) DraftFor(c).KeepCrop = true;
            return crops;
        }

        private static bool Within(Container c, Container of)
        {
            for (; c != null && of != null; c = c.Parent)
                if (c == of) return true;
            return false;
        }

        /// <summary>Area an edited glyph is going to cover, drawn a little tight.</summary>
        private static Quad Box(TextOp t, Show g)
        {
            GState s = t.State;
            double up = s.Font.UpSign * s.FontSize, w = Advance(t, g) * g.Look.Squeeze;
            RectD b = s.Font.Vertical ? new RectD(-0.5 * s.FontSize, -g.X - w, 0.5 * s.FontSize, -g.X)
                : new RectD(g.X, s.Ts + s.Font.Descent * 0.5 * up, g.X + w, s.Ts + s.Font.Ascent * 0.8 * up);
            return Quad.FromRect(b, t.ToPage * g.Look.Move);
        }

        // ---------------------------------------------------------------- writing text operators

        private void WritePlans()
        {
            OpenSpans();
            foreach (TextOp t in planOrder)
                foreach (Show g in plans[t].Added)
                {
                    g.Look.Z = Math.Min(g.Look.Z, t.Z);
                    g.Look.Before.Add(t.Bounds);
                    if (g.Char == null || g.Char.Text != " ") g.Look.After.Add(Box(t, g).Bounds);
                }

            foreach (TextOp t in planOrder)
            {
                Plan p = plans[t];
                Draft d = DraftFor(t.Container);
                List<Show> stay = new List<Show>();
                int slot = -1;
                for (int i = 0; i < p.Taken.Length; i++)
                    if (!p.Taken[i]) stay.Add(new Show { X = t.Glyphs[i].X, Char = t.Glyphs[i].Char });
                    else if (slot < 0) slot = stay.Count;

                for (int i = 0; i < p.Added.Count;)
                {
                    Look look = p.Added[i].Look;
                    List<Show> part = new List<Show>();
                    List<Quad> area = new List<Quad>();
                    for (; i < p.Added.Count && p.Added[i].Look == look; i++)
                    {
                        part.Add(p.Added[i]);
                        area.Add(Box(t, p.Added[i]));
                    }
                    if (look.ToFront)
                    {
                        Container top = t.Container;
                        while (top.Kind == ContainerKind.Form) top = top.Parent;
                        GrowBoxes(top, area, Slack, top);
                        Draft f = DraftFor(top);
                        Standalone(f.Tail, f, t, part, look, top.StartCtm);
                        f.MarkTail |= p.Mark;
                        continue;
                    }
                    Spot spot = FindSpot(t.Container, t, look.Z, false, look.Before, look.After, area);
                    if (spot == null)
                    {
                        // Glyphs have absolute positions, so the order only matters for reading.
                        stay.InsertRange(slot, part);
                        slot += part.Count;
                        continue;
                    }
                    ByteWriter w = new ByteWriter().Byte('\n');
                    Standalone(w, d, t, part, look, spot.Ctm);
                    Put(spot, w, p.Mark);
                }
                Cut(d, t.Start, t.End, InPlace(d, t, stay), p.Mark);
            }
        }

        /// <summary>Font size that makes another font of the document look as big as the operator's own.</summary>
        internal static double OwnSize(TextOp t, DocFont f) { return t.State.FontSize * t.State.Font.EmScale / f.Font.EmScale; }

        /// <summary>Glyph width in text space, spacing excluded.</summary>
        private static double Advance(TextOp t, Show g)
        {
            GState s = t.State;
            if (g.Font != null) return g.Font.Width(g.Gid) * s.FontSize * s.Font.EmScale * s.Th;
            if (g.Own != null) return g.Char.Width * OwnSize(t, g.Own) * s.Th;
            return s.Font.Vertical ? -g.Char.AdvanceY * s.FontSize : g.Char.Width * s.FontSize * s.Th;
        }

        /// <summary>Text state while glyphs are being written, compared with what the operator had.</summary>
        private sealed class Pen
        {
            /// <summary>Position in the operator's text space; NaN when a matrix has to be written first.</summary>
            public double X;
            public DocFont Own;
            public EmbeddedFont Font;
            public double Squeeze = 1, Alpha = -1;
            public int Color = -1;
            public Look Moved;
            public bool Mirrored, UsedMatrix;

            /// <summary>Inside a span that states the meaning of the glyph.</summary>
            public bool InSpan;
        }

        /// <summary>Replacement for one operator that leaves everything after it unaffected.</summary>
        private byte[] InPlace(Draft d, TextOp t, List<Show> glyphs)
        {
            GState s = t.State;
            ByteWriter w = new ByteWriter();
            if (t.Kind == '"') w.Num(t.WordSpace).Raw(" Tw ").Num(t.CharSpace).Raw(" Tc ");
            if (t.Kind == '\'' || t.Kind == '"') w.Raw("T* ");

            bool recolor = false;
            foreach (Show g in glyphs)
                if (g.Look != null && g.Look.Color >= 0) recolor = true;
            // A colour inherited from outside a form cannot be named, so it is saved around the text instead.
            bool split = recolor && t.Container.Kind != ContainerKind.Page && s.Tr < 4 && (Unset(s.Fill) || Unset(s.Stroke));
            Pen pen = new Pen();
            if (split)
            {
                w.Raw("ET q BT ");
                pen.UsedMatrix = true;
                pen.X = double.NaN;
            }
            WriteGlyphs(w, d, t, glyphs, pen, true);
            if (split) w.Raw("ET Q BT ");
            else
            {
                SetPaint(w, d, t, pen, -1, -1);
                if (pen.Font != null || pen.Own != null) OwnFont(w, d, t);
                if (pen.Squeeze != 1) w.Num(s.Th * 100).Raw(" Tz ");
            }

            if (!pen.UsedMatrix)
            {
                if (t.Follow == Follow.Pen) Jump(w, t, t.Advance - pen.X);
            }
            else if (t.Follow == Follow.Line) w.Mat(t.Tlm).Raw(" Tm");
            else if (t.Follow == Follow.Pen) RestorePen(w, t);

            int n = w.Length;
            while (n > 0 && w.Buffer[n - 1] == ' ') n--;
            byte[] b = new byte[n];
            Buffer.BlockCopy(w.Buffer, 0, b, 0, n);
            return b;
        }

        private static bool Unset(Paint p) { return p.ColorStart < 0 && p.SpaceStart < 0; }

        /// <summary>Brings back both the line matrix and the pen position, as if the original text had been shown.</summary>
        private static void RestorePen(ByteWriter w, TextOp t)
        {
            Matrix inv;
            if (t.Tlm.TryInvert(out inv))
            {
                PointD o = (t.Tm * inv).Apply(0, 0);
                bool vert = t.State.Font.Vertical;
                double along = vert ? -o.Y : o.X, across = vert ? o.X : o.Y;
                if (Math.Abs(across) < 1e-6 * Math.Max(1, Math.Abs(t.State.FontSize)))
                {
                    w.Mat(t.Tlm).Raw(" Tm ");
                    Jump(w, t, along + t.Advance);
                    return;
                }
            }
            w.Mat(t.Shift(t.Advance) * t.Tm).Raw(" Tm");
        }

        /// <summary>Text space distance covered by a TJ number of -1000 (or +1000 when writing vertically).</summary>
        private static double Em(TextOp t, double size, double squeeze)
        {
            GState s = t.State;
            return s.Font.Vertical ? -size : size * s.Th * squeeze;
        }

        /// <summary>Moves the pen by a distance in text space without showing anything.</summary>
        private static void Jump(ByteWriter w, TextOp t, double by)
        {
            double em = Em(t, t.State.FontSize, 1), n = em == 0 ? 0 : Math.Round(-by * 1000 / em, 3);
            if (Math.Abs(n) >= 0.02) w.Raw("[").Num(n).Raw("] TJ");
        }

        private void WriteGlyphs(ByteWriter w, Draft d, TextOp t, List<Show> glyphs, Pen pen, bool inPlace)
        {
            GState s = t.State;
            Matrix inv;
            bool canMove = s.Ctm.TryInvert(out inv) && inPlace;
            List<byte> run = new List<byte>();
            bool open = false;
            foreach (Show g in glyphs)
            {
                Look look = g.Look;
                double squeeze = look == null ? 1 : look.Squeeze, alpha = look == null || !inPlace ? -1 : look.Alpha;
                int color = look == null || !inPlace ? -1 : look.Color;
                Look moved = canMove && look != null && !look.Move.IsIdentity ? look : null;
                // Some Type 3 fonts are drawn upside down and turned over by the text matrix; a normal font is not.
                double upSign = g.Font != null ? 1 : g.Own != null ? g.Own.Font.UpSign : s.Font.UpSign;
                double size = g.Font != null ? s.FontSize * s.Font.EmScale : g.Own != null ? OwnSize(t, g.Own) : s.FontSize;
                bool mirrored = upSign != s.Font.UpSign, place = moved != pen.Moved || mirrored != pen.Mirrored || double.IsNaN(pen.X);
                bool told = g.Char != null && g.Char.Told;

                if (open && (place || told || pen.InSpan || g.Font != pen.Font || g.Own != pen.Own || squeeze != pen.Squeeze || color != pen.Color || alpha != pen.Alpha))
                {
                    EndShow(w, run, pen);
                    open = false;
                }
                if (place)
                {
                    Matrix m = t.Shift(g.X) * t.Tm;
                    if (mirrored) m = new Matrix(1, 0, 0, -1, 0, 2 * s.Ts) * m;
                    w.Mat(moved == null ? m : m * (s.Ctm * moved.Move * inv)).Raw(" Tm ");
                    pen.X = g.X;
                    pen.Moved = moved;
                    pen.Mirrored = mirrored;
                    pen.UsedMatrix = true;
                }
                if (g.Font != pen.Font || g.Own != pen.Own)
                {
                    if (g.Font != null) w.Name(FontName(d, g.Font)).Byte(' ').Num(size).Raw(" Tf ");
                    else if (g.Own != null) w.Name(AddResource(d, "Font", g.Own.Ref, "SPf")).Byte(' ').Num(size).Raw(" Tf ");
                    else OwnFont(w, d, t);
                    pen.Font = g.Font;
                    pen.Own = g.Own;
                }
                if (squeeze != pen.Squeeze)
                {
                    w.Num(s.Th * 100 * squeeze).Raw(" Tz ");
                    pen.Squeeze = squeeze;
                }
                if (color != pen.Color || alpha != pen.Alpha) SetPaint(w, d, t, pen, color, alpha);

                if (told)
                {
                    PdfStr text = PdfStr.FromText(g.Char.Text);
                    w.Raw("/Span <</ActualText ").Str(text.Bytes, text.Hex).Raw(">> BDC ");
                    pen.InSpan = true;
                }
                if (!open) w.Byte('[');
                open = true;
                double em = Em(t, size, squeeze), adj = em == 0 ? 0 : Math.Round((pen.X - g.X) * 1000 / em, 2);
                if (adj != 0)
                {
                    Flush(w, run);
                    w.Num(adj);
                    pen.X -= adj / 1000 * em;
                }
                int code = g.Font != null ? g.Gid : g.Char.Code, len = g.Font != null ? 2 : g.Char.Len;
                for (int i = len - 1; i >= 0; i--) run.Add((byte)(code >> (8 * i)));
                double gap = s.Tc + (len == 1 && code == 32 ? s.Tw : 0);
                pen.X += s.Font.Vertical ? Advance(t, g) - gap : (Advance(t, g) + gap * s.Th) * squeeze;
            }
            if (open) EndShow(w, run, pen);
        }

        private static void EndShow(ByteWriter w, List<byte> run, Pen pen)
        {
            Flush(w, run);
            w.Raw("] TJ ");
            if (pen.InSpan) w.Raw("EMC ");
            pen.InSpan = false;
        }

        private static void Flush(ByteWriter w, List<byte> run)
        {
            if (run.Count > 0) w.Str(run.ToArray(), false);
            run.Clear();
        }

        /// <summary>A complete text object that does not depend on where in the content it is placed.</summary>
        private void Standalone(ByteWriter w, Draft target, TextOp t, List<Show> glyphs, Look look, Matrix ctmThere)
        {
            GState s = t.State;
            Matrix inv;
            if (!ctmThere.TryInvert(out inv)) inv = Matrix.Identity;
            bool fill = s.Tr % 4 != 1, stroke = s.Tr % 4 == 1 || s.Tr % 4 == 2;
            w.Raw("q ");
            Transform(w, s.Ctm * look.Move * inv);
            if (look.ToFront || look.Reveal)
            {
                double fa = look.Alpha >= 0 ? look.Alpha : s.FillAlpha * s.GroupAlpha, sa = look.Alpha >= 0 ? look.Alpha : s.StrokeAlpha * s.GroupAlpha;
                if (fa < 1 || sa < 1) w.Name(AddResource(target, "ExtGState", Opacity(fa, sa), "SPg")).Raw(" gs ");
                CarryPaint(w, target, t.Container, s, true);
                if (stroke) CarryPaint(w, target, t.Container, s, false);
                if (stroke) w.Num(s.LineWidth).Raw(" w ");
            }
            else
            {
                CopyState(w, t.Container.Data, s, stroke);
                if (look.Alpha >= 0) w.Name(AddResource(target, "ExtGState", Opacity(look.Alpha, look.Alpha), "SPg")).Raw(" gs ");
            }
            if (look.Color >= 0) Rgb(w, look.Color, fill, stroke);
            w.Raw("BT ");
            OwnFont(w, target, t);
            w.Num(s.Tc).Raw(" Tc ").Num(s.Tw).Raw(" Tw ").Num(s.Th * 100).Raw(" Tz ").Num(s.Ts).Raw(" Ts ").Int(look.Reveal ? 0 : s.Tr & 3).Raw(" Tr ");
            WriteGlyphs(w, target, t, glyphs, new Pen { X = double.NaN }, false);
            w.Raw("ET Q\n");
        }

        private void OwnFont(ByteWriter w, Draft d, TextOp t)
        {
            GState s = t.State;
            string name = s.FontName;
            // Set by an ExtGState, inherited from outside the form, or used in another content stream.
            if (name == null || d.Container != t.Container)
            {
                PdfDict all = name == null ? null : doc.GetDict(t.Container.Resources, "Font");
                PdfObj font = all == null ? null : all[name];
                name = AddResource(d, "Font", font ?? s.Font.Dict, "SPf");
            }
            w.Name(name).Byte(' ').Num(s.FontSize).Raw(" Tf ");
        }

        private string FontName(Draft d, EmbeddedFont f)
        {
            embedded.Reserve(f);
            return AddResource(d, "Font", f.Ref, "SPf");
        }

        // ---------------------------------------------------------------- colour and graphics state

        private static PdfDict Opacity(double fill, double stroke)
        {
            return new PdfDict().With("Type", new PdfName("ExtGState")).With("ca", new PdfNum(Math.Round(fill, 4))).With("CA", new PdfNum(Math.Round(stroke, 4)));
        }

        private static void Rgb(ByteWriter w, int color, bool fill, bool stroke)
        {
            string c = "";
            for (int shift = 16; shift >= 0; shift -= 8) c += NumFormat.Format(Math.Round(((color >> shift) & 255) / 255.0, 4)) + " ";
            if (fill) w.Raw(c).Raw("rg ");
            if (stroke) w.Raw(c).Raw("RG ");
        }

        /// <summary>Switches colour and opacity inside a text object; -1 goes back to what the operator had.</summary>
        private void SetPaint(ByteWriter w, Draft d, TextOp t, Pen pen, int color, double alpha)
        {
            GState s = t.State;
            bool fill = s.Tr % 4 != 1, stroke = s.Tr % 4 == 1 || s.Tr % 4 == 2;
            if (color != pen.Color)
            {
                if (color >= 0) Rgb(w, color, fill, stroke);
                else
                {
                    if (fill) CopyPaint(w, t.Container.Data, s.Fill, "0 g ");
                    if (stroke) CopyPaint(w, t.Container.Data, s.Stroke, "0 G ");
                }
                pen.Color = color;
            }
            if (alpha == pen.Alpha) return;
            w.Name(AddResource(d, "ExtGState", alpha >= 0 ? Opacity(alpha, alpha) : Opacity(s.FillAlpha, s.StrokeAlpha), "SPg")).Raw(" gs ");
            pen.Alpha = alpha;
        }

        /// <summary>Repeats the operators that set a colour.</summary>
        private static void CopyPaint(ByteWriter w, byte[] data, Paint p, string initial)
        {
            if (p.SpaceStart >= 0) w.Bytes(data, p.SpaceStart, p.SpaceEnd - p.SpaceStart).Byte(' ');
            if (p.ColorStart >= 0) w.Bytes(data, p.ColorStart, p.ColorEnd - p.ColorStart).Byte(' ');
            if (Unset(p)) w.Raw(initial);
        }

        /// <summary>Sets a colour in another content stream, taking along the resources it names.</summary>
        private void CarryPaint(ByteWriter w, Draft target, Container from, GState s, bool fill)
        {
            Paint p = fill ? s.Fill : s.Stroke;
            if (Unset(p))
            {
                if (from.Outer != null) CarryPaint(w, target, from.Parent, from.Outer, fill);
                else w.Raw(fill ? "0 g " : "0 G ");
                return;
            }
            foreach (int[] r in new[] { new[] { p.SpaceStart, p.SpaceEnd }, new[] { p.ColorStart, p.ColorEnd } })
            {
                if (r[0] < 0) continue;
                PdfLexer lx = new PdfLexer(from.Data, r[0], r[1]);
                while (lx.Next() != Tok.Eof)
                {
                    if (lx.Type == Tok.Name)
                    {
                        string category = r[0] == p.SpaceStart ? "ColorSpace" : "Pattern";
                        PdfDict all = doc.GetDict(from.Resources, category);
                        PdfObj value = all == null ? null : all[lx.Text];
                        w.Name(value == null || target.Container == from ? lx.Text : AddResource(target, category, value, "SPc"));
                    }
                    else w.Bytes(from.Data, lx.Start, lx.Pos - lx.Start);
                    w.Byte(' ');
                }
            }
        }

        /// <summary>Repeats the operators that made up a graphics state, for content that moves elsewhere.</summary>
        private static void CopyState(ByteWriter w, byte[] data, GState s, bool stroke)
        {
            List<string> names = new List<string>();
            for (GsChain g = s.Gs; g != null; g = g.Older)
                if (!names.Contains(g.Name)) names.Add(g.Name);
            for (int i = names.Count - 1; i >= 0; i--) w.Name(names[i]).Raw(" gs ");
            CopyPaint(w, data, s.Fill, "");
            if (!stroke) return;
            CopyPaint(w, data, s.Stroke, "");
            w.Num(s.LineWidth).Raw(" w ");
            foreach (int[] r in new[] { new[] { s.CapStart, s.CapEnd }, new[] { s.JoinStart, s.JoinEnd }, new[] { s.MiterStart, s.MiterEnd }, new[] { s.DashStart, s.DashEnd } })
                if (r[1] > r[0]) w.Bytes(data, r[0], r[1] - r[0]).Byte(' ');
        }

        private static void CopyClips(ByteWriter w, byte[] data, ClipChain c)
        {
            if (c == null) return;
            CopyClips(w, data, c.Older);
            Matrix inv;
            if (!c.Ctm.TryInvert(out inv)) return;
            Transform(w, c.Ctm);
            w.Bytes(data, c.Start, c.End - c.Start).Raw(" n ");
            Transform(w, inv);
        }

        private static void Transform(ByteWriter w, Matrix m)
        {
            if (!m.IsIdentity) w.Mat(m).Raw(" cm ");
        }

        /// <summary>
        /// A span overrides what copy and search see; after an edit it would still give the old words. So it loses them, and every
        /// glyph that nobody could read without them gets a span of its own, also in operators that stay as they are.
        /// </summary>
        private void OpenSpans()
        {
            HashSet<Span> open = new HashSet<Span>();
            foreach (TextOp t in planOrder)
                for (Span s = t.Span; s != null && open.Add(s); s = s.Outer) StripActualText(DraftFor(s.Container), s);
            if (open.Count == 0) return;
            foreach (TextOp t in model.Texts)
                if (t.Span != null && open.Contains(t.Span) && Array.Exists(t.Glyphs, delegate(Glyph g) { return g.Char.Told; })) PlanFor(t);
        }

        private void StripActualText(Draft d, Span s)
        {
            PdfLexer lx = new PdfLexer(s.Container.Data, s.Start, s.End);
            if (lx.Next() != Tok.Name) return;
            ByteWriter w = new ByteWriter().Name(lx.Text);
            lx.Next();
            PdfObj p = lx.ParseObject(false);
            PdfName named = p as PdfName;
            PdfDict all = named == null ? null : doc.GetDict(s.Container.Resources, "Properties"), props = p as PdfDict ?? (all == null ? null : doc.GetDict(all, named.Value));
            int id = props == null ? -1 : doc.GetInt(props, "MCID", -1);
            if (id < 0) w.Raw(" BMC");
            else w.Raw(" <</MCID ").Int(id).Raw(">> BDC");
            Cut(d, s.Start, s.End, w.ToArray(), false);
        }

        // ---------------------------------------------------------------- content streams and resources

        private Draft DraftFor(Container c)
        {
            Draft d;
            if (!drafts.TryGetValue(c, out d)) drafts[c] = d = new Draft { Container = c };
            return d;
        }

        private static void Cut(Draft d, int start, int end, byte[] with, bool mark)
        {
            d.Splices.Add(new Splice { Start = start, End = end, With = with, Mark = mark });
        }

        /// <summary>Notes that a picture or form was taken out of the content once.</summary>
        private void TakeOut(Draft d, string name)
        {
            for (Container c = name == null ? null : d.Container; c != null; c = c.Borrows ? c.Parent : null)
            {
                int n;
                Draft x = DraftFor(c);
                x.Gone.TryGetValue(name, out n);
                x.Gone[name] = n + 1;
            }
        }

        /// <summary>What the page does not show any more should not stay in the file either, where others could find it.</summary>
        private void Tidy(Draft d)
        {
            foreach (KeyValuePair<string, int> kv in d.Gone)
            {
                int uses;
                if (d.Needed.Contains(kv.Key) || !d.Container.Uses.TryGetValue(kv.Key, out uses) || uses > kv.Value) continue;
                if (d.Resources == null) d.Resources = d.Container.Resources.Clone();
                PdfDict all = doc.GetDict(d.Resources, "XObject");
                if (all == null) continue;
                PdfRef r = all[kv.Key] as PdfRef;
                if (r != null) result.Taken.Add(new KeyValuePair<string, int>(kv.Key, r.Num));
                d.Resources["XObject"] = all.Clone().With(kv.Key, null);
            }
        }

        /// <summary>Name of a resource, added to the container's dictionary unless it is already there.</summary>
        private string AddResource(Draft d, string category, PdfObj value, string prefix)
        {
            string name = ResourceName(d, category, value, prefix);
            d.Needed.Add(name);
            return name;
        }

        private string ResourceName(Draft d, string category, PdfObj value, string prefix)
        {
            if (d.Resources == null) d.Resources = d.Container.Resources.Clone();
            PdfDict group = doc.GetDict(d.Resources, category) ?? new PdfDict();
            PdfRef r = value as PdfRef;
            foreach (KeyValuePair<string, PdfObj> kv in group.Map)
            {
                PdfRef o = kv.Value as PdfRef;
                if (ReferenceEquals(kv.Value, value) || (r != null && o != null && r.Num == o.Num)) return kv.Key;
            }
            int n = 1;
            while (group.Has(prefix + n)) n++;
            d.Resources[category] = group.Clone().With(prefix + n, value);
            return prefix + n;
        }

        private byte[] NewData(Draft d)
        {
            Container c = d.Container;
            byte[] old = c.Data;
            ByteWriter w = new ByteWriter();
            bool crop = d.KeepCrop && !d.Grown, wrap = d.Tail.Length > 0 && (!c.EndsClean || crop);
            if (wrap)
            {
                w.Raw("q\n");
                if (crop) Box(w, c.Box);
                foreach (int[] q in c.StrayRestores) Cut(d, q[0], q[1], new byte[0], false);
            }
            // Operands without an operator, such as an array that is never closed, would swallow what comes next.
            if (d.Tail.Length > 0) Cut(d, c.OpsEnd, old.Length, new byte[0], false);
            // Splices at the same position stay in the order in which they were added.
            int[] order = new int[d.Splices.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, delegate(int a, int b)
            {
                int k = d.Splices[a].Start.CompareTo(d.Splices[b].Start);
                return k != 0 ? k : a.CompareTo(b);
            });
            int pos = 0;
            foreach (int i in order)
            {
                Splice s = d.Splices[i];
                if (s.Start < pos) continue;
                w.Bytes(old, pos, s.Start - pos);
                pos = s.End;
                if (s.With.Length == 0) continue;
                if (w.Length > 0 && PdfLexer.IsRegular(w.Buffer[w.Length - 1]) && PdfLexer.IsRegular(s.With[0])) w.Byte(' ');
                int from = w.Length;
                w.Bytes(s.With);
                if (s.Mark) result.Mark(c.Path, from, w.Length);
                if (pos < old.Length && PdfLexer.IsRegular(old[pos]) && PdfLexer.IsRegular(s.With[s.With.Length - 1])) w.Byte(' ');
            }
            w.Bytes(old, pos, old.Length - pos);
            if (d.Tail.Length == 0) return w.ToArray();

            w.Byte('\n');
            if (wrap)
            {
                if (c.EndsInText) w.Raw("ET ");
                for (int i = 0; i <= c.OpenSaves; i++) w.Raw("Q ");
                w.Byte('\n');
            }
            int tail = w.Length;
            w.Bytes(d.Tail.Buffer, 0, d.Tail.Length);
            if (d.MarkTail) result.Mark(c.Path, tail, w.Length);
            return w.ToArray();
        }

        /// <summary>Applies everything as one undoable change.</summary>
        public EditResult Apply()
        {
            bool nested = doc.InTransaction;
            if (!nested) doc.Begin();
            try
            {
                WritePlans();
                foreach (EmbeddedFont f in usedFonts) embedded.Write(f);
                // Children first: a copied form changes the name its parent invokes.
                for (int i = model.Containers.Count - 1; i >= 0; i--)
                {
                    Draft d;
                    if (!drafts.TryGetValue(model.Containers[i], out d)) continue;
                    MoveOut(d);
                    Store(d);
                }
                StoreAnnotations();
                foreach (KeyValuePair<int, PdfObj> kv in added) doc.Set(kv.Key, kv.Value);
                foreach (KeyValuePair<int, PdfDict> kv in others) doc.Set(kv.Key, kv.Value);
                if (pageDict != null) doc.Set(model.Page.Num, pageDict);
                if (!nested) result.Changes = doc.Commit();
                return result;
            }
            catch
            {
                if (!nested) doc.Rollback();
                throw;
            }
        }

        private PdfDict EditPage() { return pageDict ?? (pageDict = model.Page.Dict.Clone()); }

        private void Store(Draft d)
        {
            Tidy(d);
            Container c = d.Container;
            foreach (PdfStream f in d.Lent)
            {
                PdfDict all = d.Resources ?? c.Resources;
                f.Dict["Resources"] = model.Containers.Exists(delegate(Container x) { return x.Parent == c && x.Borrows; }) ? all : Named(all, f);
            }
            if (d.Splices.Count == 0 && d.Tail.Length == 0 && d.Box == null)
            {
                // A part without resources of its own was the last to use something of these.
                if (c.Kind == ContainerKind.Page && d.Resources != null) EditPage()["Resources"] = d.Resources;
                return;
            }
            byte[] data = NewData(d);
            if (c.Kind == ContainerKind.Page)
            {
                // The small picture of the page that some programs keep in the file shows the old state.
                EditPage()["Thumb"] = null;
                EditPage()["Contents"] = doc.Add(new PdfStream(new PdfDict(), data));
                if (d.Resources != null) EditPage()["Resources"] = d.Resources;
                return;
            }

            PdfDict sd = c.Stream.Dict.Clone();
            foreach (string k in new[] { "Filter", "F", "DecodeParms", "DP", "Length" }) sd[k] = null;
            if (d.Resources != null) sd["Resources"] = d.Resources;
            if (d.Box != null) sd["BBox"] = PdfArray.Of(d.Box.Value.X0, d.Box.Value.Y0, d.Box.Value.X1, d.Box.Value.Y1);
            PdfRef copy = doc.Add(new PdfStream(sd, data));
            if (c.Kind == ContainerKind.Annotation)
            {
                SetAppearance(c, d, copy);
                return;
            }
            // Other pages may use the same form, so this page gets its own copy.
            Draft parent = DraftFor(c.Parent);
            TakeOut(parent, c.DoName);
            string name = AddResource(parent, "XObject", copy, "SPx");
            Cut(parent, c.DoStart, c.DoEnd, new ByteWriter().Name(name).Raw(" Do").ToArray(), false);
        }

        // ---------------------------------------------------------------- annotations

        private PdfDict EditAnnotation(int index)
        {
            PdfDict d;
            if (annotations.TryGetValue(index, out d)) return d;
            return annotations[index] = ((PdfDict)doc.Resolve(doc.GetArray(model.Page.Dict, "Annots")[index])).Clone();
        }

        private void SetAppearance(Container c, Draft d, PdfRef form)
        {
            PdfDict a = EditAnnotation(c.AnnotIndex);
            PdfDict ap = doc.GetDict(a, "AP").Clone();
            PdfDict states = doc.Get(ap, "N") as PdfDict;
            if (states == null) ap["N"] = form;
            else ap["N"] = states.Clone().With(doc.GetName(a, "AS"), form);
            a["AP"] = ap;
            if (d.Box != null)
            {
                RectD r = Quad.FromRect(d.Box.Value, c.StartCtm).Bounds;
                a["Rect"] = PdfArray.Of(r.X0, r.Y0, r.X1, r.Y1);
            }
            if (newTexts.Count == 0) return;

            // Viewers that rebuild the appearance take the words from these entries.
            string text = TextOf(c);
            if (c.AnnotSubtype == "FreeText") a["Contents"] = PdfStr.FromText(text);
            a["RC"] = null;
            if (c.AnnotSubtype == "Widget") SetFieldValue(a, text);
        }

        private string TextOf(Container c)
        {
            StringBuilder sb = new StringBuilder();
            HashSet<TextLine> skip = new HashSet<TextLine>();
            foreach (TextLine l in model.Lines)
            {
                Container top = l.Container;
                while (top.Kind == ContainerKind.Form) top = top.Parent;
                if (top != c || skip.Contains(l)) continue;
                foreach (TextLine t in l.Twins) skip.Add(t);
                string s;
                if (!newTexts.TryGetValue(l, out s)) s = l.Text;
                if (s.Length == 0) continue;
                if (sb.Length > 0) sb.Append('\r');
                sb.Append(s);
            }
            return sb.ToString();
        }

        /// <summary>A text field keeps its value in the field dictionary, which may be a parent of the widget.</summary>
        private void SetFieldValue(PdfDict widget, string text)
        {
            PdfDict d = widget;
            int num = 0;
            for (int depth = 0; d != null && !d.Has("FT") && depth < 10; depth++)
            {
                PdfRef r = d["Parent"] as PdfRef;
                num = r == null ? 0 : r.Num;
                d = doc.Resolve(r) as PdfDict;
            }
            if (d == null || doc.GetName(d, "FT") != "Tx") return;
            if (num == 0) d["V"] = PdfStr.FromText(text);
            else others[num] = d.Clone().With("V", PdfStr.FromText(text));
        }

        private void MoveAnnotation(int index, Matrix move)
        {
            PdfDict a = EditAnnotation(index);
            double[] v = doc.GetNums(a, "Rect", 4);
            RectD b = Quad.FromRect(new RectD(v[0], v[1], v[2], v[3]), move).Bounds;
            a["Rect"] = PdfArray.Of(b.X0, b.Y0, b.X1, b.Y1);
            foreach (string k in new[] { "QuadPoints", "L", "Vertices", "CL" })
                if (doc.GetArray(a, k) != null) a[k] = MovePoints(doc.GetArray(a, k), move);
            PdfArray ink = doc.GetArray(a, "InkList");
            if (ink == null) return;
            PdfArray n = new PdfArray();
            foreach (PdfObj o in ink.Items)
            {
                PdfArray p = doc.Resolve(o) as PdfArray;
                if (p != null) n.Items.Add(MovePoints(p, move));
            }
            a["InkList"] = n;
        }

        private PdfArray MovePoints(PdfArray p, Matrix m)
        {
            PdfArray n = new PdfArray();
            for (int i = 0; i + 1 < p.Count; i += 2)
            {
                PdfNum x = doc.Resolve(p[i]) as PdfNum, y = doc.Resolve(p[i + 1]) as PdfNum;
                PointD t = m.Apply(x == null ? 0 : x.Value, y == null ? 0 : y.Value);
                n.Items.Add(new PdfNum(t.X));
                n.Items.Add(new PdfNum(t.Y));
            }
            return n;
        }

        private void StoreAnnotations()
        {
            if (annotations.Count == 0 && removedAnnotations.Count == 0) return;
            PdfArray old = doc.GetArray(model.Page.Dict, "Annots"), list = old.Clone();
            bool listChanged = removedAnnotations.Count > 0;
            foreach (KeyValuePair<int, PdfDict> kv in annotations)
            {
                PdfRef r = old[kv.Key] as PdfRef;
                if (r != null) doc.Set(r.Num, kv.Value);
                else
                {
                    list.Items[kv.Key] = kv.Value;
                    listChanged = true;
                }
            }

            // Popups and replies go together with the annotation they belong to.
            HashSet<int> gone = new HashSet<int>();
            for (int before = -1; before != removedAnnotations.Count;)
            {
                before = removedAnnotations.Count;
                foreach (int i in removedAnnotations)
                    if (old[i] is PdfRef) gone.Add(((PdfRef)old[i]).Num);
                for (int i = 0; i < old.Count; i++)
                {
                    PdfDict a = doc.Resolve(old[i]) as PdfDict;
                    PdfRef to = a == null ? null : (doc.GetName(a, "Subtype") == "Popup" ? a["Parent"] : a["IRT"]) as PdfRef;
                    if (to != null && gone.Contains(to.Num)) removedAnnotations.Add(i);
                }
            }
            List<int> order = new List<int>(removedAnnotations);
            order.Sort();
            for (int i = order.Count - 1; i >= 0; i--)
            {
                PdfRef r = old[order[i]] as PdfRef;
                list.Items.RemoveAt(order[i]);
                if (r == null) continue;
                RemoveField(r);
                // Whatever still refers to it (structure tree, actions) now refers to nothing.
                doc.Set(r.Num, PdfNull.Value);
            }
            if (listChanged) EditPage()["Annots"] = list;
        }

        /// <summary>Takes a deleted form field out of the field tree.</summary>
        private void RemoveField(PdfRef r)
        {
            PdfDict field = doc.GetObj(r.Num) as PdfDict;
            if (field == null || doc.GetName(field, "Subtype") != "Widget") return;
            PdfRef parent = field["Parent"] as PdfRef, form = doc.Root["AcroForm"] as PdfRef, root = doc.Trailer["Root"] as PdfRef;
            if (parent != null)
            {
                PdfDict p = Other(parent);
                if (p != null) p["Kids"] = Without(doc.GetArray(p, "Kids"), r.Num);
                return;
            }
            PdfDict f = form != null ? Other(form) : doc.GetDict(doc.Root, "AcroForm");
            if (f == null) return;
            if (form == null)
            {
                f = f.Clone();
                Other(root)["AcroForm"] = f;
            }
            f["Fields"] = Without(doc.GetArray(f, "Fields"), r.Num);
        }

        /// <summary>Editable copy of an object outside the page.</summary>
        private PdfDict Other(PdfRef r)
        {
            PdfDict d;
            if (others.TryGetValue(r.Num, out d)) return d;
            d = doc.Resolve(r) as PdfDict;
            return d == null ? null : others[r.Num] = d.Clone();
        }

        private static PdfArray Without(PdfArray a, int num)
        {
            if (a == null) return null;
            PdfArray c = a.Clone();
            c.Items.RemoveAll(delegate(PdfObj o)
            {
                PdfRef x = o as PdfRef;
                return x != null && x.Num == num;
            });
            return c;
        }
    }
}
