using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    public enum ContainerKind
    {
        Page,
        Form,
        Annotation
    }

    /// <summary>One content stream as executed on the page: the page itself, a form XObject or an annotation appearance.</summary>
    public sealed class Container
    {
        public ContainerKind Kind;
        public Container Parent;
        public byte[] Data;
        public PdfDict Resources;

        /// <summary>The form/appearance stream and its object number (0 when it is a direct object).</summary>
        public PdfStream Stream;
        public int StreamNum;

        /// <summary>Bytes of the "/Name Do" that invoked a form, inside <see cref="Parent"/>'s data.</summary>
        public int DoStart, DoEnd;
        public string DoName;

        /// <summary>Position in /Annots and subtype, for annotation appearances.</summary>
        public int AnnotIndex = -1;
        public string AnnotSubtype;

        public int Depth;

        /// <summary>State in the parent at the point of invocation; null for the page itself.</summary>
        public GState Outer;

        /// <summary>Content space to page space at the start of the stream.</summary>
        public Matrix StartCtm = Matrix.Identity;

        /// <summary>/BBox in content space. Forms and annotations cannot paint outside it.</summary>
        public RectD Box;
        public bool HasBox;

        /// <summary>What it really paints, in page space. The box is often that of the whole page, as with watermarks.</summary>
        public RectD Shown = RectD.Empty;

        /// <summary>Damage to repair before anything is appended: q without Q, Q without q, BT without ET.</summary>
        public int OpenSaves;
        public readonly List<int[]> StrayRestores = new List<int[]>();
        public bool EndsInText;

        /// <summary>Offset after the last operator.</summary>
        public int OpsEnd;

        /// <summary>True when content appended at the end starts from the initial graphics state.</summary>
        public bool EndsClean;

        /// <summary>Identifies the same container again after the page was edited and parsed anew.</summary>
        public string Path
        {
            get
            {
                if (Kind == ContainerKind.Annotation) return "A" + AnnotIndex;
                return Parent == null ? "P" : Parent.Path + "/" + Order;
            }
        }

        /// <summary>Position among the forms invoked by the parent.</summary>
        public int Order;
        public int ChildForms;

        /// <summary>How often the content names each picture and form of <see cref="Resources"/>.</summary>
        internal readonly Dictionary<string, int> Uses = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>It has no resources of its own.</summary>
        internal bool Borrows { get { return Parent != null && Parent.Resources == Resources; } }
    }

    /// <summary>Colour in effect. The operator bytes are remembered so the exact colour can be set again.</summary>
    public sealed class Paint
    {
        public static readonly Paint Black = new Paint { SpaceStart = -1, ColorStart = -1 };

        public double R, G, B;
        public bool IsPattern;

        /// <summary>Bytes of the colour space operator (-1 when none was used in this container).</summary>
        public int SpaceStart, SpaceEnd;

        /// <summary>Bytes of the colour operator (-1 when the colour was inherited from outside).</summary>
        public int ColorStart, ColorEnd;

        public PdfObj Space;

        public Paint AsInherited()
        {
            Paint p = (Paint)MemberwiseClone();
            p.SpaceStart = p.ColorStart = -1;
            return p;
        }

        public int Argb
        {
            get { return unchecked((int)0xFF000000) | (To8(R) << 16) | (To8(G) << 8) | To8(B); }
        }

        private static int To8(double v) { return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255))); }
    }

    /// <summary>ExtGState names applied so far, newest first.</summary>
    public sealed class GsChain
    {
        public readonly string Name;
        public readonly GsChain Older;

        public GsChain(string name, GsChain older)
        {
            Name = name;
            Older = older;
        }
    }

    /// <summary>Clip paths applied so far in one container, newest first.</summary>
    public sealed class ClipChain
    {
        /// <summary>Bytes of the path and its W operator, without the operator that ends the path.</summary>
        public readonly int Start, End;
        public readonly Matrix Ctm;
        public readonly ClipChain Older;

        /// <summary>This one and all older ones are upright boxes, so that their bounds say everything.</summary>
        public readonly bool Plain;

        public ClipChain(int start, int end, Matrix ctm, ClipChain older, bool box)
        {
            Start = start;
            End = end;
            Ctm = ctm;
            Older = older;
            Plain = box && (older == null || older.Plain);
        }
    }

    /// <summary>One q ... Q pair; lets an edited text leave a clip that would cut it off.</summary>
    public sealed class SaveFrame
    {
        public SaveFrame Outer;

        /// <summary>State outside the pair, i.e. what Q brings back.</summary>
        public GState Saved;

        /// <summary>Offset just after the matching Q, or -1 when nothing can be inserted there.</summary>
        public int End = -1;
    }

    /// <summary>Graphics and text state. Shared by reference between items until something changes it.</summary>
    public sealed class GState
    {
        public Matrix Ctm = Matrix.Identity;
        public double Tc, Tw, Th = 1, Tl, Ts;
        public int Tr;
        public PdfFont Font;
        public string FontName;
        public double FontSize;
        public Paint Fill = Paint.Black, Stroke = Paint.Black;
        public double FillAlpha = 1, StrokeAlpha = 1;

        /// <summary>Alpha that the enclosing groups multiply on top.</summary>
        public double GroupAlpha = 1;
        public bool Blend, SoftMask;
        public double LineWidth = 1;

        /// <summary>Bytes of the last J, j, M and d operators in this container, as start/end pairs.</summary>
        public int CapStart, CapEnd, JoinStart, JoinEnd, MiterStart, MiterEnd, DashStart, DashEnd;

        /// <summary>Bounds of everything that clips, and of only the clip paths of this container.</summary>
        public RectD Clip = RectD.Infinite, OwnClip = RectD.Infinite;
        public ClipChain Clips;
        public GsChain Gs;
        public bool Captured;

        public GState Clone()
        {
            GState g = (GState)MemberwiseClone();
            g.Captured = false;
            return g;
        }

        public bool OpaqueFill { get { return FillAlpha * GroupAlpha > 0.97 && !Blend && !SoftMask; } }
    }

    public abstract class PageItem
    {
        /// <summary>Paint order; higher is on top.</summary>
        public int Z;
        public Container Container;

        /// <summary>Bytes of the operator(s), operands included, in Container.Data.</summary>
        public int Start, End;
        public GState State;
        public SaveFrame Frame;
        public RectD Bounds;

        /// <summary>Belongs to a layer or annotation that is switched off.</summary>
        public bool Hidden;
    }

    public enum Follow
    {
        /// <summary>The next operator sets its own position; nothing to restore.</summary>
        None,

        /// <summary>The next operator moves relative to the start of the line.</summary>
        Line,

        /// <summary>The next text continues where this one ends.</summary>
        Pen
    }

    public struct Glyph
    {
        public FontChar Char;

        /// <summary>Start along the writing direction, in text space from the operator's matrix.</summary>
        public double X;

        /// <summary>Visible width, and distance to where the next glyph naturally starts.</summary>
        public double W, Adv;

        /// <summary>Lies under something opaque painted later.</summary>
        public bool Covered;
    }

    /// <summary>One text showing operator (Tj, TJ, ' or ").</summary>
    public sealed class TextOp : PageItem
    {
        public char Kind;
        public Matrix Tm, Tlm;
        public Glyph[] Glyphs;

        /// <summary>Total displacement along the writing direction, spacing included.</summary>
        public double Advance;
        public Follow Follow;

        /// <summary>The innermost part around it that states its text, if there is one.</summary>
        internal Span Span;

        /// <summary>Operands of the " operator.</summary>
        public double WordSpace, CharSpace;

        public Matrix ToPage { get { return Tm * State.Ctm; } }

        /// <summary>Text space point for a position along the writing direction.</summary>
        public Matrix Shift(double x) { return State.Font.Vertical ? Matrix.Translate(0, -x) : Matrix.Translate(x, 0); }

        public Quad GlyphBox(int i)
        {
            Glyph g = Glyphs[i];
            GState s = State;
            if (s.Font.Vertical)
            {
                double cx = -g.Char.OriginX * s.FontSize, half = g.Char.Width * s.FontSize;
                return Quad.FromRect(new RectD(cx, -g.X - g.W, cx + half, -g.X), ToPage);
            }
            double up = s.Font.UpSign * s.FontSize;
            return Quad.FromRect(new RectD(g.X, s.Ts + s.Font.Descent * up, g.X + g.W, s.Ts + s.Font.Ascent * up), ToPage);
        }

        public override string ToString()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (Glyph g in Glyphs) sb.Append(g.Char.Text);
            return sb.ToString();
        }
    }

    public enum ShapeKind
    {
        Path,
        Image,
        Shading,

        /// <summary>A whole form XObject.</summary>
        Form,

        /// <summary>A whole annotation (stamp, highlight, text box ...).</summary>
        Annotation
    }

    /// <summary>Anything painted that is not text: the things that can lie over text.</summary>
    public sealed class ShapeItem : PageItem
    {
        public ShapeKind Kind;
        public Quad Quad;

        /// <summary>Bounds with the line width but without any clipping; Bounds is the visible part.</summary>
        public RectD Extent;

        /// <summary>Flattened outline in page space, null when it is just <see cref="Quad"/> or too complex.</summary>
        public PointD[][] Outline;
        public bool EvenOdd, Fill, Stroke, HasClip, Opaque;

        /// <summary>Other operators, such as a colour, stand between the path and the operator that paints it.</summary>
        public bool Mixed;

        /// <summary>Content space the path was built in.</summary>
        public Matrix PathCtm;
        public int PixelWidth, PixelHeight;

        /// <summary>The picture itself. One that is written into the content has the short names used there.</summary>
        public PdfStream Image;
        public bool Inline;

        /// <summary>What the content calls the picture or form, and what the resources have under that name.</summary>
        public string Name;
        internal PdfObj Ref;

        /// <summary>A picture that only says where to paint; the colour comes from the page.</summary>
        public bool Stencil;

        /// <summary>Contents, for forms and annotations.</summary>
        public Container Content;

        /// <summary>The part of the page that someone would call this shape; empty when there is nothing to see.</summary>
        public RectD Body { get { return Kind == ShapeKind.Form ? Content.Shown.Intersect(Bounds) : Bounds; } }

        /// <summary>From its own space to the page.</summary>
        private Matrix Own { get { return Kind == ShapeKind.Image ? State.Ctm : Kind == ShapeKind.Path ? PathCtm : Kind == ShapeKind.Form ? Content.StartCtm : Matrix.Identity; } }

        /// <summary>
        /// The sides that someone would take hold of. Those of something turned are turned too; whatever is cropped
        /// or made of many parts has an upright box around what can be seen of it.
        /// </summary>
        public Quad Grip
        {
            get
            {
                RectD seen = Body;
                Quad upright = Quad.FromRect(seen, Matrix.Identity), own = Quad;
                if (seen.IsEmpty || Kind == ShapeKind.Annotation || Kind == ShapeKind.Shading) return upright;
                if (Outline != null && !FourSides(Outline, out own))
                {
                    Matrix there = Own, back;
                    if (there.IsUpright || !there.TryInvert(out back)) return upright;
                    RectD b = RectD.Empty;
                    foreach (PointD[] part in Outline)
                        foreach (PointD p in part) b.Add(back.Apply(p));
                    own = Quad.FromRect(b, there);
                }
                if (own.IsUpright) return upright;
                RectD all = own.Bounds;
                double near = 0.5 + (Stroke ? State.LineWidth * Math.Sqrt(Math.Abs(State.Ctm.Det)) : 0);
                if (Math.Abs(all.X0 - seen.X0) > near || Math.Abs(all.Y0 - seen.Y0) > near || Math.Abs(all.X1 - seen.X1) > near || Math.Abs(all.Y1 - seen.Y1) > near) return upright;
                // Counter-clockwise, like everything else that has corners here.
                return (own.P1 - own.P0).Cross(own.P3 - own.P0) < 0 ? new Quad(own.P1, own.P0, own.P3, own.P2) : own;
            }
        }

        /// <summary>By how many degrees someone who reads the page sees it turned, counter-clockwise.</summary>
        /// <param name="page">By how much the page itself is turned.</param>
        /// <param name="shown">What is known about the picture, if it is one: the file may hold it lying on its side.</param>
        public double AngleOn(int page, Picture shown = null)
        {
            Matrix m = Own, back;
            if (shown != null && shown.Upright.TryInvert(out back)) m = back * m;
            if (Kind == ShapeKind.Path && m.IsUpright)
            {
                // A drawing has no upper side; what counts is how far it is from being straight.
                Quad g = Grip;
                double skew = g.IsUpright ? 0 : Math.Atan2(g.P1.Y - g.P0.Y, g.P1.X - g.P0.X) * 180 / Math.PI;
                return skew - 90 * Math.Round(skew / 90);
            }
            if (Kind == ShapeKind.Annotation || Kind == ShapeKind.Shading) return 0;
            double a = Math.Atan2(m.B, m.A) * 180 / Math.PI - page;
            a -= 360 * Math.Round(a / 360);
            // One that is mirrored counts as mirrored whichever way makes it less turned.
            return m.Det < 0 && Math.Abs(a) > 90 ? a - 180 * Math.Sign(a) : a;
        }

        /// <summary>Nothing but a straight line, whatever number of pieces it has.</summary>
        internal bool IsStraight(out PointD along)
        {
            along = new PointD();
            if (Kind != ShapeKind.Path) return false;
            PointD[][] all = Outline ?? new[] { new[] { Quad.P0, Quad.P1, Quad.P2, Quad.P3 } };
            PointD from = all[0].Length == 0 ? Quad.P0 : all[0][0];
            foreach (PointD[] part in all)
                foreach (PointD p in part)
                    if ((p - from).Length > along.Length) along = p - from;
            double n = along.Length;
            if (n < 1e-3) return false;
            along = along * (1 / n);
            foreach (PointD[] part in all)
                foreach (PointD p in part)
                    if (Math.Abs(along.Cross(p - from)) > 1e-3) return false;
            return true;
        }

        /// <summary>An outline with four corners and opposite sides alike.</summary>
        private static bool FourSides(PointD[][] outline, out Quad q)
        {
            q = new Quad();
            if (outline.Length != 1) return false;
            PointD[] p = outline[0];
            int n = p.Length;
            if (n == 5 && (p[4] - p[0]).Length < 1e-3) n = 4;
            if (n != 4 || (p[0] - p[1] + p[2] - p[3]).Length > 1e-3 * (p[2] - p[0]).Length) return false;
            q = new Quad(p[0], p[1], p[2], p[3]);
            return true;
        }

        public bool Covers(PointD p)
        {
            if (!Bounds.Contains(p)) return false;
            if (Outline == null) return Quad.Contains(p);
            int wind = 0, cross = 0;
            foreach (PointD[] s in Outline)
                for (int i = 0, j = s.Length - 1; i < s.Length; j = i++)
                {
                    PointD a = s[j], b = s[i];
                    if (a.Y <= p.Y == b.Y <= p.Y) continue;
                    double x = a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                    if (x <= p.X) continue;
                    cross++;
                    wind += b.Y > a.Y ? 1 : -1;
                }
            return EvenOdd ? (cross & 1) != 0 : wind != 0;
        }

        /// <summary>Hit test for picking: outlines are easier to grab than their exact width.</summary>
        public bool Hit(PointD p, double tolerance)
        {
            if (!Bounds.Inflate(tolerance).Contains(p)) return false;
            if (Fill || Kind != ShapeKind.Path) return Covers(p) || (Bounds.Width < 2 * tolerance || Bounds.Height < 2 * tolerance);
            if (Outline == null) return true;
            foreach (PointD[] s in Outline)
                for (int i = 1; i < s.Length; i++)
                    if (Distance(p, s[i - 1], s[i]) <= tolerance) return true;
            return false;
        }

        /// <summary>True for the same picture, box or stamp in the same place of another page.</summary>
        public bool Repeats(ShapeItem o)
        {
            const double near = 1.5;
            return Kind == o.Kind && Fill == o.Fill && Stroke == o.Stroke && PixelWidth == o.PixelWidth && PixelHeight == o.PixelHeight
                && (Kind != ShapeKind.Path || !Fill || State.Fill.Argb == o.State.Fill.Argb)
                && Math.Abs(Bounds.X0 - o.Bounds.X0) < near && Math.Abs(Bounds.Y0 - o.Bounds.Y0) < near && Math.Abs(Bounds.X1 - o.Bounds.X1) < near && Math.Abs(Bounds.Y1 - o.Bounds.Y1) < near
                && (Content == null ? 0 : Content.ChildForms) == (o.Content == null ? 0 : o.Content.ChildForms)
                && (Kind != ShapeKind.Form || Alike(Content, o.Content)) && (Kind != ShapeKind.Image || Same(Image, o.Image));
        }

        /// <summary>Scanned pages all have a picture of the same size in the same place, yet every one is different.</summary>
        private static bool Same(PdfStream a, PdfStream b)
        {
            if (a == b) return true;
            if (a.Len != b.Len || a.CryptNum != b.CryptNum) return false;
            for (int i = 0; i < a.Len; i++)
                if (a.Buf[a.Off + i] != b.Buf[b.Off + i]) return false;
            return true;
        }

        /// <summary>A header may tell the number of the page. Whole pages that someone wrapped up are something else.</summary>
        private static bool Alike(Container a, Container b) { return a.Stream == b.Stream || Math.Abs(a.Data.Length - b.Data.Length) <= 16 + Math.Max(a.Data.Length, b.Data.Length) / 10; }

        private static double Distance(PointD p, PointD a, PointD b)
        {
            PointD d = b - a;
            double len = d.Dot(d), t = len < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (p - a).Dot(d) / len));
            return (p - (a + d * t)).Length;
        }
    }

    /// <summary>A font of the file together with what a resource dictionary needs to name it.</summary>
    public sealed class DocFont
    {
        public PdfFont Font;
        internal PdfObj Ref;
        private Dictionary<string, FontChar> told;

        /// <summary>The same glyph with the meaning that the page states for it.</summary>
        internal FontChar Tell(FontChar c, string text)
        {
            FontChar r;
            if (told == null) told = new Dictionary<string, FontChar>(StringComparer.Ordinal);
            if (told.TryGetValue(text, out r) && r.Code == c.Code) return r;
            r = c.With(text);
            if (!told.ContainsKey(text)) told[text] = r;
            return r;
        }

        /// <summary>Codes that show one character, or null. Also knows glyphs whose meaning only the page tells.</summary>
        public FontChar[] Encode(string text)
        {
            FontChar c;
            FontChar[] r = Font.Encode(text);
            return r != null || told == null || !told.TryGetValue(text, out c) ? r : new[] { c };
        }
    }

    /// <summary>Everything found on one page, in paint order, plus the text lines built from it.</summary>
    public sealed class PageModel
    {
        public PdfDocument Doc;
        public PdfPage Page;

        /// <summary>State of the page this was read from; see <see cref="EditSession"/>.</summary>
        public int Version;
        public Container Root;
        public readonly List<Container> Containers = new List<Container>();
        public readonly List<TextOp> Texts = new List<TextOp>();
        public readonly List<ShapeItem> Shapes = new List<ShapeItem>();
        public List<TextLine> Lines = new List<TextLine>();
        internal readonly Rules Rules = new Rules();

        private readonly Dictionary<PdfFont, List<DocFont>> sisters = new Dictionary<PdfFont, List<DocFont>>();
        private readonly Dictionary<PdfFont, DocFont> docFonts = new Dictionary<PdfFont, DocFont>();

        /// <summary>
        /// Other fonts of this page with the same typeface. Word, for one, writes plain letters and
        /// accented ones with two fonts, and every form brings its own subset.
        /// </summary>
        internal List<DocFont> Sisters(PdfFont font)
        {
            List<DocFont> r;
            if (sisters.TryGetValue(font, out r)) return r;
            sisters[font] = r = new List<DocFont>();
            string key = FontLibrary.Key(font.Name);
            if (key.Length == 0 || !Replaceable(font)) return r;
            HashSet<PdfDict> seen = new HashSet<PdfDict> { font.Dict };
            foreach (Container c in Containers)
            {
                PdfDict all = Doc.GetDict(c.Resources, "Font");
                if (all == null) continue;
                foreach (KeyValuePair<string, PdfObj> kv in all.Map)
                {
                    PdfDict d = Doc.Resolve(kv.Value) as PdfDict;
                    if (d == null || !seen.Add(d)) continue;
                    // Only a font that is numbered instead of named has to be opened to know what it is.
                    string other = PdfFont.PlainName(PdfFont.NameOf(Doc, d));
                    if (FontLibrary.Key(other) != key && !other.StartsWith("CIDFont+", StringComparison.Ordinal)) continue;
                    PdfFont f = Doc.FontFor(d);
                    if (FontLibrary.Key(f.Name) == key && Replaceable(f)) r.Add(Remember(f, kv.Value));
                }
            }
            return r;
        }

        /// <summary>Every font that text on the page uses, in order of appearance.</summary>
        public List<DocFont> UsedFonts()
        {
            List<DocFont> r = new List<DocFont>();
            foreach (TextOp t in Texts)
            {
                DocFont f = t.Hidden || !Replaceable(t.State.Font) ? null : FontOf(t);
                if (f != null && !r.Contains(f)) r.Add(f);
            }
            return r;
        }

        /// <summary>The bold, italic or plain sibling of a font, if the page has it with every character of a text.</summary>
        public DocFont Variant(PdfFont font, bool bold, bool italic, string text)
        {
            string key = FontLibrary.BaseKey(font.Name);
            if (key.Length == 0) return null;
            foreach (DocFont f in UsedFonts())
            {
                if (f.Font.Bold != bold || f.Font.Italic != italic || FontLibrary.BaseKey(f.Font.Name) != key) continue;
                bool all = true;
                foreach (string c in LineLayout.Characters(LineLayout.Clean(text))) all &= c == " " || f.Encode(c) != null;
                if (all) return f;
            }
            return null;
        }

        /// <summary>The font an operator uses, for use elsewhere.</summary>
        public DocFont FontOf(TextOp t)
        {
            PdfFont f = t.State.Font;
            DocFont r;
            if (docFonts.TryGetValue(f, out r)) return r;
            PdfDict all = t.State.FontName == null ? null : Doc.GetDict(t.Container.Resources, "Font");
            return Remember(f, (all == null ? null : all[t.State.FontName]) ?? f.Dict);
        }

        private DocFont Remember(PdfFont f, PdfObj reference)
        {
            DocFont r;
            if (!docFonts.TryGetValue(f, out r)) docFonts[f] = r = new DocFont { Font = f, Ref = reference };
            return r;
        }

        /// <summary>Glyphs of this font can be mixed with those of another one.</summary>
        internal static bool Replaceable(PdfFont f) { return !f.Vertical; }
    }
}
