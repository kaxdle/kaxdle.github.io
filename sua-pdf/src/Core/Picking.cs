using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    /// <summary>Something the user can pick on a page: a line of text or a shape.</summary>
    public sealed class Layer
    {
        public readonly TextLine Line;
        public readonly ShapeItem Shape;

        /// <summary>Text that lies under something at the place that was asked for.</summary>
        public bool Covered;

        public Layer(TextLine line) { Line = line; }
        public Layer(ShapeItem shape) { Shape = shape; }

        public int Z { get { return Line != null ? Line.Z : Shape.Z; } }
        public Quad Box { get { return Line != null ? Line.Box : Quad.FromRect(Shape.Body, Matrix.Identity); } }

        /// <summary>The same thing, although the object may be another one after the page was parsed again.</summary>
        public bool Is(Layer o) { return o != null && Line == o.Line && Shape == o.Shape; }
    }

    /// <summary>Finds out what lies at a point of a page.</summary>
    public static class Picking
    {
        /// <summary>Everything at a point, from the top down.</summary>
        public static List<Layer> At(PageModel m, PointD p, double reach)
        {
            List<Layer> r = new List<Layer>();
            HashSet<TextLine> twins = new HashSet<TextLine>();
            foreach (TextLine l in m.Lines)
            {
                if (l.Hidden || twins.Contains(l) || !Hit(l, p, reach)) continue;
                foreach (TextLine t in l.Twins) twins.Add(t);
                r.Add(new Layer(l) { Covered = CoveredAt(l, p) });
            }
            foreach (ShapeItem s in m.Shapes)
                if (!s.Hidden && s.Body.Inflate(reach).Contains(p) && s.Hit(p, reach)) r.Add(new Layer(s));
            r.Sort(delegate(Layer a, Layer b) { return b.Z.CompareTo(a.Z); });
            return r;
        }

        /// <summary>
        /// Which of the layers a click means. Readable text goes first even when something transparent lies
        /// over it, and with <paramref name="through"/> so does text that is hidden from view.
        /// </summary>
        public static Layer Best(PageModel m, List<Layer> layers, bool through)
        {
            foreach (Layer l in layers)
                if (l.Line != null && !l.Line.Invisible && (through || !l.Covered)) return l;
            RectD page = m.Page.Box;
            Layer last = null;
            foreach (Layer l in layers)
            {
                if (l.Line != null && l.Line.Invisible) return l;
                if (l.Shape == null) continue;
                // A background the size of the page is hardly ever what someone wants to grab.
                if (Share(l.Shape, page) < 0.8) return Whole(m, layers, l);
                last = last ?? l;
            }
            return last;
        }

        /// <summary>
        /// The stamp, or the small drawing that was put on the page in one piece, that something is part of;
        /// the thing itself when there is no such group or nothing else in it.
        /// </summary>
        public static Layer Whole(PageModel m, List<Layer> layers, Layer part)
        {
            Layer best = part;
            Container inside = part.Line != null ? part.Line.First.Container : part.Shape.Container;
            foreach (Layer g in layers)
                if (g.Shape != null && g.Shape.Content != null && Within(inside, g.Shape.Content) && (g.Shape.Kind == ShapeKind.Annotation || Share(g.Shape, m.Page.Box) < 0.3)) best = g;
            if (best == part) return part;
            Container group = best.Shape.Content;
            foreach (ShapeItem s in m.Shapes)
                if (s != part.Shape && s.Content == null && Within(s.Container, group)) return best;
            foreach (TextLine l in m.Lines)
                if (l != part.Line && Within(l.First.Container, group)) return best;
            return part;
        }

        private static double Share(ShapeItem s, RectD page)
        {
            RectD b = s.Body.Intersect(page);
            return b.IsEmpty ? 0 : b.Width * b.Height / Math.Max(1, page.Width * page.Height);
        }

        /// <summary>What a click on the same spot picks after <paramref name="current"/>; it goes round in circles.</summary>
        public static Layer Next(List<Layer> layers, Layer current)
        {
            for (int i = 0; i < layers.Count; i++)
                if (layers[i].Is(current)) return layers[(i + 1) % layers.Count];
            return layers.Count == 0 ? null : layers[0];
        }

        /// <summary>A line in a newer reading of the page, after it was moved; null when it is gone.</summary>
        public static Layer Moved(PageModel m, TextLine old, Matrix move)
        {
            PointD at = move.Apply(old.Box.Center);
            TextLine best = null;
            double least = double.MaxValue;
            foreach (TextLine l in m.Lines)
            {
                double d = (l.Box.Center - at).Length;
                if (l.Text != old.Text) d += 10 * old.Size;
                if (d >= least || l.Hidden) continue;
                least = d;
                best = l;
            }
            return best == null || least > 12 * old.Size ? null : new Layer(best) { Covered = best.Covered };
        }

        public static Layer Moved(PageModel m, ShapeItem old, Matrix move)
        {
            RectD at = Quad.FromRect(old.Bounds, move).Bounds;
            ShapeItem best = null;
            double least = double.MaxValue;
            foreach (ShapeItem s in m.Shapes)
            {
                if (s.Kind != old.Kind || s.Hidden) continue;
                RectD b = s.Bounds;
                double d = Math.Abs(b.X0 - at.X0) + Math.Abs(b.Y0 - at.Y0) + Math.Abs(b.X1 - at.X1) + Math.Abs(b.Y1 - at.Y1) + 1e-3 * Math.Abs(s.Z - old.Z);
                if (d >= least) continue;
                least = d;
                best = s;
            }
            return best == null ? null : new Layer(best);
        }

        /// <summary>Lines and shapes that lie inside an area.</summary>
        public static List<Layer> Inside(PageModel m, Quad area)
        {
            List<Layer> r = new List<Layer>();
            HashSet<TextLine> twins = new HashSet<TextLine>();
            foreach (TextLine l in m.Lines)
            {
                double a, b;
                if (l.Hidden || twins.Contains(l) || !l.Ink(out a, out b)) continue;
                foreach (TextLine t in l.Twins) twins.Add(t);
                Quad q = l.Slice(a, b);
                if (area.Contains(q.Center) && area.Contains(l.At(a, 0)) && area.Contains(l.At(b, 0))) r.Add(new Layer(l));
            }
            foreach (ShapeItem s in m.Shapes)
            {
                if (s.Hidden || s.Body.IsEmpty) continue;
                Quad q = Quad.FromRect(s.Body, Matrix.Identity);
                bool all = true;
                for (int i = 0; i < 4; i++) all &= area.Contains(q[i]);
                if (all && !Holds(s, m, area)) r.Add(new Layer(s));
            }
            return r;
        }

        /// <summary>A form counts through its parts, unless it is empty.</summary>
        private static bool Holds(ShapeItem s, PageModel m, Quad area)
        {
            if (s.Content == null || s.Kind == ShapeKind.Annotation) return s.Container != m.Root && Top(s.Container) == ContainerKind.Annotation;
            foreach (TextOp t in m.Texts)
                if (Within(t.Container, s.Content)) return true;
            foreach (ShapeItem o in m.Shapes)
                if (o != s && Within(o.Container, s.Content)) return true;
            return false;
        }

        private static ContainerKind Top(Container c)
        {
            while (c.Kind == ContainerKind.Form) c = c.Parent;
            return c.Kind;
        }

        private static bool Within(Container c, Container of)
        {
            for (; c != null; c = c.Parent)
                if (c == of) return true;
            return false;
        }

        private static bool Hit(TextLine l, PointD p, double reach)
        {
            PointD d = p - l.Origin;
            double det = l.U.Cross(l.Up);
            if (Math.Abs(det) < 1e-9) return false;
            double s = d.Cross(l.Up) / det, h = l.U.Cross(d) / det;
            return s >= l.Start - reach && s <= l.End + reach && h >= Math.Min(l.Ascent, l.Descent) - reach && h <= Math.Max(l.Ascent, l.Descent) + reach;
        }

        /// <summary>Character of the line's text in front of which the caret goes for a click at a point.</summary>
        public static int CaretFor(TextLine l, PointD p)
        {
            double s = (p - l.Origin).Dot(l.U), nearest = double.MaxValue;
            int pos = 0, best = 0;
            foreach (Cluster c in l.Clusters)
            {
                if (Nearer(l, c.S0, s, ref nearest)) best = pos;
                pos += c.Text.Length;
                if (Nearer(l, c.S1, s, ref nearest)) best = pos;
            }
            return best;
        }

        /// <summary>Where several letters begin or end at one place, those on the side of the click count.</summary>
        private static bool Nearer(TextLine l, double edge, double s, ref double nearest)
        {
            double d = Math.Abs(edge - s), same = 0.01 * l.Size;
            if (s > edge ? d > nearest + same : d >= nearest) return false;
            nearest = Math.Min(d, nearest);
            return true;
        }

        private static bool CoveredAt(TextLine l, PointD p)
        {
            double s = (p - l.Origin).Dot(l.U), nearest = double.MaxValue;
            bool covered = l.Covered;
            foreach (LineGlyph g in l.Glyphs)
            {
                double d = Math.Abs((g.S0 + g.S1) / 2 - s);
                if (d >= nearest) continue;
                nearest = d;
                covered = g.Op.Glyphs[g.Index].Covered;
            }
            return covered;
        }
    }
}
