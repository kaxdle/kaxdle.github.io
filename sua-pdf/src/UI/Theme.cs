using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>Colours, fonts and screen scaling shared by all parts of the window.</summary>
    internal static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentSoft = Color.FromArgb(224, 233, 254);
        public static readonly Color AccentLine = Color.FromArgb(147, 178, 247);
        public static readonly Color Under = Color.FromArgb(217, 72, 15);
        public static readonly Color Text = Color.FromArgb(31, 36, 45);
        public static readonly Color Dim = Color.FromArgb(98, 106, 120);
        public static readonly Color Off = Color.FromArgb(170, 176, 186);
        public static readonly Color Line = Color.FromArgb(218, 222, 229);
        public static readonly Color Panel = Color.White;
        public static readonly Color Hover = Color.FromArgb(240, 243, 248);
        public static readonly Color Press = Color.FromArgb(226, 231, 239);
        public static readonly Color Desk = Color.FromArgb(229, 232, 238);
        public static readonly Color Warn = Color.FromArgb(180, 83, 9);
        public static readonly Color WarnSoft = Color.FromArgb(255, 246, 224);
        public static readonly Color Bad = Color.FromArgb(185, 28, 28);
        public static readonly Color BadSoft = Color.FromArgb(254, 232, 232);

        private static float scale;
        private static Font normal, small, bold, title;

        /// <summary>Screen pixels per design pixel. The program is told once and does not follow the window to another screen.</summary>
        public static float Scale
        {
            get
            {
                if (scale == 0)
                    using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = Math.Max(1, g.DpiX / 96);
                return scale;
            }
        }

        public static int Px(double v) { return (int)Math.Round(v * Scale); }

        public static Font Normal { get { return normal ?? (normal = new Font("Segoe UI", 9f)); } }
        public static Font Small { get { return small ?? (small = new Font("Segoe UI", 8.25f)); } }
        public static Font Bold { get { return bold ?? (bold = new Font("Segoe UI", 9f, FontStyle.Bold)); } }
        public static Font Title { get { return title ?? (title = new Font("Segoe UI", 15f)); } }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
            if (d <= 0)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Rectangle r, Color fill, Color edge, double radius)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Px(radius)))
            {
                if (fill.A > 0)
                    using (Brush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (edge.A > 0)
                    using (Pen e = new Pen(edge, Math.Max(1, Scale * 0.9f))) g.DrawPath(e, p);
            }
            g.SmoothingMode = old;
        }

        public static void Write(Graphics g, string text, Font font, Rectangle r, Color color, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }

        public static Size Measure(string text, Font font) { return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding); }

        public static int MeasureHeight(string text, Font font, int width)
        {
            return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height;
        }

        public static Color FromRgb(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        public static int ToRgb(Color c) { return (c.R << 16) | (c.G << 8) | c.B; }
    }
}
