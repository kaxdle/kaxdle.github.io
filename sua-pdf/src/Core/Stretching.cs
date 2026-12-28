using System;

namespace SuaPdf.Core
{
    /// <summary>
    /// What pulling at the box around something does to it. Handles 0 to 3 are the corners in the order of the box,
    /// 4 to 7 the middles of the sides that start there.
    /// </summary>
    public static class Stretching
    {
        public const int Corners = 4, Handles = 8;

        /// <summary>Nothing gets smaller than this, in points.</summary>
        private const double Least = 2;
        private const double Tiny = 1e-6;

        /// <summary>Place of a handle in the box, from 0 to 1 in both directions.</summary>
        public static PointD Place(int handle)
        {
            int n = handle % 4;
            if (handle < Corners) return new PointD(n == 1 || n == 2 ? 1 : 0, n >= 2 ? 1 : 0);
            return new PointD(n == 1 ? 1 : n == 3 ? 0 : 0.5, n == 0 ? 0 : n == 2 ? 1 : 0.5);
        }

        /// <param name="by">How far the handle is pulled, in page space.</param>
        /// <param name="even">Keep the proportions, as text always does.</param>
        /// <param name="after">The box as it is then.</param>
        public static Matrix By(Layer l, int handle, PointD by, bool even, out Quad after)
        {
            Quad box = l.Box;
            PointD u = box.P1 - box.P0, v = box.P3 - box.P0, at = Place(handle);
            double wide = u.Length, high = v.Length;
            // A line has no size across, so nobody can pull at that. Any direction will do for it.
            if (wide < Tiny) u = high < Tiny ? new PointD(1, 0) : new PointD(v.Y, -v.X) * (1 / high);
            if (high < Tiny) v = new PointD(-u.Y, u.X) * (1 / u.Length);
            Matrix unit = new Matrix(u.X, u.Y, v.X, v.Y, box.P0.X, box.P0.Y), back, move = Matrix.Identity;
            after = box;
            if (!unit.TryInvert(out back)) return move;

            PointD pull = back.ApplyVector(by.X, by.Y);
            double right = wide < Tiny ? 0 : 2 * at.X - 1, up = high < Tiny ? 0 : 2 * at.Y - 1, x = 1 + right * pull.X, y = 1 + up * pull.Y;
            if (even || l.Line != null)
            {
                PointD d = u * right + v * up, stays = unit.Apply(wide < Tiny ? 0 : 1 - at.X, high < Tiny ? 0 : 1 - at.Y);
                double k = handle < Corners ? 1 + by.Dot(d) / Math.Max(Tiny, d.Dot(d)) : right == 0 ? y : x;
                move = Matrix.ScaleAt(Limit(k, Math.Max(wide, high)), stays);
                after = box.Transform(move);
                return move;
            }
            x = wide < Tiny ? 1 : Limit(x, wide);
            y = high < Tiny ? 1 : Limit(y, high);
            double left = (1 - at.X) * (1 - x), low = (1 - at.Y) * (1 - y);
            after = new Quad(unit.Apply(left, low), unit.Apply(left + x, low), unit.Apply(left + x, low + y), unit.Apply(left, low + y));

            // The box is around the line of a frame, but the line does not become as much longer as the frame does.
            ShapeItem s = l.Shape;
            RectD inner = new RectD(0, 0, 1, 1);
            if (s != null && s.Kind == ShapeKind.Path && s.Stroke && box.IsUpright) inner = Quad.FromRect(s.Quad.Bounds, back).Bounds.Intersect(inner);
            double thicker = 1;
            for (int i = 0; i < 4; i++)
            {
                double x0, y0, kx = Along(inner.X0, inner.X1, left, x, thicker, out x0), ky = Along(inner.Y0, inner.Y1, low, y, thicker, out y0);
                move = back * new Matrix(kx, 0, 0, ky, x0, y0) * unit;
                if (s != null) thicker = PageEditor.Thicker(s, move);
            }
            if (wide < Tiny || high < Tiny) after = box.Transform(move);
            return move;
        }

        private static double Limit(double k, double length)
        {
            return Math.Max(length > Least ? Least / length : 1, Math.Min(Math.Max(50, 3000 / Math.Max(Tiny, length)), k));
        }

        /// <summary>In one direction: how much what is inside the line has to be stretched, and where it starts.</summary>
        /// <param name="a">Where the inside starts and ends in a box from 0 to 1.</param>
        /// <param name="low">Where the box starts afterwards, and how long it is.</param>
        /// <param name="thicker">What happens to the thickness of the line.</param>
        private static double Along(double a, double b, double low, double length, double thicker, out double start)
        {
            bool thin = b - a < Tiny;
            // Across a rule there is nothing but its thickness.
            double k = thin ? length : Math.Max(1e-3, (length - (a + 1 - b) * thicker) / (b - a));
            start = thin ? low : low + a * thicker - k * a;
            return k;
        }
    }
}
