using System;
using System.Globalization;

namespace SuaPdf.Core
{
    public struct PointD
    {
        public double X, Y;

        public PointD(double x, double y)
        {
            X = x;
            Y = y;
        }

        public static PointD operator +(PointD a, PointD b) { return new PointD(a.X + b.X, a.Y + b.Y); }
        public static PointD operator -(PointD a, PointD b) { return new PointD(a.X - b.X, a.Y - b.Y); }
        public static PointD operator *(PointD a, double k) { return new PointD(a.X * k, a.Y * k); }

        public double Length { get { return Math.Sqrt(X * X + Y * Y); } }
        public double Dot(PointD o) { return X * o.X + Y * o.Y; }
        public double Cross(PointD o) { return X * o.Y - Y * o.X; }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.##}, {1:0.##})", X, Y);
        }
    }

    /// <summary>Axis aligned rectangle with X0 &lt;= X1 and Y0 &lt;= Y1.</summary>
    public struct RectD
    {
        public double X0, Y0, X1, Y1;

        public RectD(double x0, double y0, double x1, double y1)
        {
            X0 = Math.Min(x0, x1);
            Y0 = Math.Min(y0, y1);
            X1 = Math.Max(x0, x1);
            Y1 = Math.Max(y0, y1);
        }

        public static RectD Infinite { get { return new RectD(-1e9, -1e9, 1e9, 1e9); } }

        /// <summary>Inverted rectangle: the neutral element of <see cref="Add"/>.</summary>
        public static RectD Empty
        {
            get
            {
                RectD r = new RectD();
                r.X0 = r.Y0 = double.MaxValue;
                r.X1 = r.Y1 = double.MinValue;
                return r;
            }
        }

        public double Width { get { return X1 - X0; } }
        public double Height { get { return Y1 - Y0; } }
        public bool IsEmpty { get { return X1 < X0 || Y1 < Y0; } }
        public PointD Center { get { return new PointD((X0 + X1) / 2, (Y0 + Y1) / 2); } }

        public void Add(PointD p)
        {
            if (p.X < X0) X0 = p.X;
            if (p.X > X1) X1 = p.X;
            if (p.Y < Y0) Y0 = p.Y;
            if (p.Y > Y1) Y1 = p.Y;
        }

        public void Add(RectD r)
        {
            if (r.IsEmpty) return;
            Add(new PointD(r.X0, r.Y0));
            Add(new PointD(r.X1, r.Y1));
        }

        public RectD Intersect(RectD o)
        {
            RectD r = new RectD();
            r.X0 = Math.Max(X0, o.X0);
            r.Y0 = Math.Max(Y0, o.Y0);
            r.X1 = Math.Min(X1, o.X1);
            r.Y1 = Math.Min(Y1, o.Y1);
            return r;
        }

        public RectD Inflate(double d)
        {
            RectD r = this;
            r.X0 -= d;
            r.Y0 -= d;
            r.X1 += d;
            r.Y1 += d;
            return r;
        }

        public bool Contains(PointD p) { return p.X >= X0 && p.X <= X1 && p.Y >= Y0 && p.Y <= Y1; }
        public bool Contains(RectD r) { return r.X0 >= X0 && r.X1 <= X1 && r.Y0 >= Y0 && r.Y1 <= Y1; }
        public bool Overlaps(RectD r) { return r.X0 < X1 && r.X1 > X0 && r.Y0 < Y1 && r.Y1 > Y0; }
    }

    /// <summary>Four corners in drawing order; stays exact for rotated and sheared boxes.</summary>
    public struct Quad
    {
        public PointD P0, P1, P2, P3;

        public Quad(PointD p0, PointD p1, PointD p2, PointD p3)
        {
            P0 = p0;
            P1 = p1;
            P2 = p2;
            P3 = p3;
        }

        public static Quad FromRect(RectD r, Matrix m)
        {
            return new Quad(m.Apply(r.X0, r.Y0), m.Apply(r.X1, r.Y0), m.Apply(r.X1, r.Y1), m.Apply(r.X0, r.Y1));
        }

        public RectD Bounds
        {
            get
            {
                RectD r = RectD.Empty;
                r.Add(P0);
                r.Add(P1);
                r.Add(P2);
                r.Add(P3);
                return r;
            }
        }

        public PointD Center { get { return (P0 + P1 + P2 + P3) * 0.25; } }

        /// <summary>From the unit square to the four sides.</summary>
        public Matrix FromUnit { get { return new Matrix(P1.X - P0.X, P1.Y - P0.Y, P3.X - P0.X, P3.Y - P0.Y, P0.X, P0.Y); } }

        /// <summary>Its sides run along the axes.</summary>
        public bool IsUpright { get { return FromUnit.IsUpright; } }

        public PointD this[int i]
        {
            get { return i == 0 ? P0 : i == 1 ? P1 : i == 2 ? P2 : P3; }
        }

        public Quad Transform(Matrix m)
        {
            return new Quad(m.Apply(P0), m.Apply(P1), m.Apply(P2), m.Apply(P3));
        }

        /// <summary>Every side moved outwards by the same distance. A line gets a width that way.</summary>
        public Quad Grow(double by)
        {
            PointD u = P1 - P0, v = P3 - P0;
            double lu = u.Length, lv = v.Length;
            u = lu < 1e-6 ? new PointD(by, 0) : u * (by / lu);
            v = lv < 1e-6 ? new PointD(-u.Y, u.X) : v * (by / lv);
            if (lu < 1e-6 && lv >= 1e-6) u = new PointD(v.Y, -v.X);
            return new Quad(P0 - u - v, P1 + u - v, P2 + u + v, P3 - u + v);
        }

        public bool Contains(PointD p)
        {
            bool pos = false, neg = false;
            for (int i = 0; i < 4; i++)
            {
                PointD a = this[i], b = this[(i + 1) & 3];
                double c = (b - a).Cross(p - a);
                if (c > 1e-9) pos = true;
                else if (c < -1e-9) neg = true;
            }
            return !(pos && neg);
        }
    }

    /// <summary>PDF matrix [a b c d e f]; points are row vectors, so (m * n) applies m first.</summary>
    public struct Matrix
    {
        public double A, B, C, D, E, F;

        public Matrix(double a, double b, double c, double d, double e, double f)
        {
            A = a;
            B = b;
            C = c;
            D = d;
            E = e;
            F = f;
        }

        public static readonly Matrix Identity = new Matrix(1, 0, 0, 1, 0, 0);

        public static Matrix Translate(double x, double y) { return new Matrix(1, 0, 0, 1, x, y); }

        public static Matrix RotateAt(double degrees, PointD c)
        {
            double r = degrees * Math.PI / 180, cos = Math.Cos(r), sin = Math.Sin(r);
            return Translate(-c.X, -c.Y) * new Matrix(cos, sin, -sin, cos, 0, 0) * Translate(c.X, c.Y);
        }

        public static Matrix ScaleAt(double k, PointD c) { return ScaleAt(k, k, c); }

        public static Matrix ScaleAt(double x, double y, PointD c)
        {
            return new Matrix(x, 0, 0, y, c.X * (1 - x), c.Y * (1 - y));
        }

        public static Matrix operator *(Matrix m, Matrix n)
        {
            return new Matrix(
                m.A * n.A + m.B * n.C,
                m.A * n.B + m.B * n.D,
                m.C * n.A + m.D * n.C,
                m.C * n.B + m.D * n.D,
                m.E * n.A + m.F * n.C + n.E,
                m.E * n.B + m.F * n.D + n.F);
        }

        public PointD Apply(double x, double y) { return new PointD(x * A + y * C + E, x * B + y * D + F); }
        public PointD Apply(PointD p) { return Apply(p.X, p.Y); }
        public PointD ApplyVector(double x, double y) { return new PointD(x * A + y * C, x * B + y * D); }
        public double Det { get { return A * D - B * C; } }

        public bool TryInvert(out Matrix inv)
        {
            double det = Det;
            if (Math.Abs(det) < 1e-18 || double.IsNaN(det) || double.IsInfinity(det))
            {
                inv = Identity;
                return false;
            }
            inv = new Matrix(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
            return true;
        }

        /// <summary>What was upright stays so, apart from quarter turns.</summary>
        public bool IsUpright
        {
            get
            {
                const double Hardly = 2e-3;
                return (Math.Abs(B) <= Hardly * Math.Abs(A) && Math.Abs(C) <= Hardly * Math.Abs(D)) || (Math.Abs(A) <= Hardly * Math.Abs(B) && Math.Abs(D) <= Hardly * Math.Abs(C));
            }
        }

        /// <summary>The largest and the smallest factor by which it changes lengths.</summary>
        public void Factors(out double most, out double least)
        {
            double e = (A + D) / 2, f = (A - D) / 2, g = (B + C) / 2, h = (B - C) / 2, q = Math.Sqrt(e * e + h * h), r = Math.Sqrt(f * f + g * g);
            most = q + r;
            least = Math.Abs(q - r);
        }

        public bool IsIdentity
        {
            get
            {
                return Math.Abs(A - 1) < 1e-9 && Math.Abs(B) < 1e-9 && Math.Abs(C) < 1e-9 && Math.Abs(D - 1) < 1e-9
                    && Math.Abs(E) < 1e-9 && Math.Abs(F) < 1e-9;
            }
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "[{0:0.####} {1:0.####} {2:0.####} {3:0.####} {4:0.##} {5:0.##}]", A, B, C, D, E, F);
        }
    }
}
