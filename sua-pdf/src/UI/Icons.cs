using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace SuaPdf.UI
{
    internal enum Icon
    {
        None, Open, Save, Undo, Redo, Edit, AddText, Cover, Erase, See, Brush, Minus, Plus, FitWidth, Previous, Next, Delete, Front, Check, Cross,
        KeepAuto, KeepStart, KeepCenter, KeepEnd, KeepBoth, Info, Warning, Lock, Picture, Box, Letter, Group, Stamp, Down, Left, Right, Pages, Space, Rotate, Mark
    }

    /// <summary>
    /// Line drawings on a 24 by 24 grid, so that they are sharp at every screen scale. Commands: M and L with a
    /// point, C with three points, Z; O with centre and radius, R with a rectangle, and D for a dot.
    /// </summary>
    internal static class Icons
    {
        private static readonly Dictionary<Icon, string> Shapes = new Dictionary<Icon, string>
        {
            { Icon.Open, "M 3 18.5 L 3 5.5 L 9 5.5 L 11 8 L 19 8 L 19 11 M 3 18.5 L 6 11 L 22 11 L 19 18.5 Z" },
            { Icon.Save, "M 4 4 L 16.5 4 L 20 7.5 L 20 20 L 4 20 Z M 8 4 L 8 9 L 15 9 L 15 4 M 7.5 20 L 7.5 13.5 L 16.5 13.5 L 16.5 20" },
            { Icon.Undo, "M 8.5 5 L 4 9.5 L 8.5 14 M 4 9.5 L 14 9.5 C 18 9.5 20.5 11.8 20.5 14.8 C 20.5 17.8 18 20 14.5 20 L 10 20" },
            { Icon.Redo, "M 15.5 5 L 20 9.5 L 15.5 14 M 20 9.5 L 10 9.5 C 6 9.5 3.5 11.8 3.5 14.8 C 3.5 17.8 6 20 9.5 20 L 14 20" },
            { Icon.Edit, "M 4 20 L 5 15.5 L 16 4.5 L 19.5 8 L 8.5 19 Z M 13.3 7.2 L 16.8 10.7" },
            { Icon.AddText, "M 3.5 7 L 3.5 4.5 L 15.5 4.5 L 15.5 7 M 9.5 4.5 L 9.5 18.5 M 7 18.5 L 12 18.5 M 18 12.5 L 18 20.5 M 14 16.5 L 22 16.5" },
            { Icon.Cover, "R 3.5 8 17 8 M 6 11 L 9 8 M 6 16 L 14 8 M 11 16 L 19 8 M 16 16 L 20.5 11.5 M 3.5 4 L 16 4 M 3.5 20 L 13 20" },
            { Icon.Erase, "M 9 19 L 4 14 L 13.5 4.5 L 20.5 11.5 L 13 19 Z M 8.5 9.5 L 15.5 16.5 M 9 19 L 20.5 19" },
            { Icon.See, "M 2 12 C 4.5 7.5 8 5.5 12 5.5 C 16 5.5 19.5 7.5 22 12 C 19.5 16.5 16 18.5 12 18.5 C 8 18.5 4.5 16.5 2 12 Z O 12 12 3.2" },
            { Icon.Brush, "R 4 3.5 13 5.5 M 17 6.2 L 20.5 6.2 L 20.5 12 L 11 12 L 11 14.5 R 9 14.5 4 6.5" },
            { Icon.Minus, "M 5 12 L 19 12" },
            { Icon.Plus, "M 5 12 L 19 12 M 12 5 L 12 19" },
            { Icon.FitWidth, "M 3 4.5 L 3 19.5 M 21 4.5 L 21 19.5 M 6.5 12 L 17.5 12 M 9.5 9 L 6.5 12 L 9.5 15 M 14.5 9 L 17.5 12 L 14.5 15" },
            { Icon.Previous, "M 6 14.5 L 12 8.5 L 18 14.5" },
            { Icon.Next, "M 6 9.5 L 12 15.5 L 18 9.5" },
            { Icon.Down, "M 7.5 10 L 12 14.5 L 16.5 10" },
            { Icon.Left, "M 14 7.5 L 9.5 12 L 14 16.5" },
            { Icon.Right, "M 10 7.5 L 14.5 12 L 10 16.5" },
            { Icon.Delete, "M 4 7 L 20 7 M 9 7 L 9 4 L 15 4 L 15 7 M 6 7 L 7 20 L 17 20 L 18 7 M 10 11 L 10 16 M 14 11 L 14 16" },
            { Icon.Front, "M 15 9 L 15 4 L 4 4 L 4 15 L 9 15 R 9 9 11 11 M 12 14.5 L 14.5 12 L 17 14.5 M 14.5 12 L 14.5 17" },
            { Icon.Check, "M 5 12.5 L 10 17.5 L 19.5 7" },
            { Icon.Cross, "M 6.5 6.5 L 17.5 17.5 M 17.5 6.5 L 6.5 17.5" },
            { Icon.KeepAuto, "M 4 5 L 20 5 M 4 10 L 11 10 M 4 15 L 9 15 M 4 20 L 11 20 M 14.5 20 L 17.5 11 L 20.5 20 M 15.5 17.2 L 19.5 17.2" },
            { Icon.KeepStart, "M 4 5 L 20 5 M 4 10 L 13 10 M 4 15 L 18 15 M 4 20 L 11 20" },
            { Icon.KeepCenter, "M 4 5 L 20 5 M 7.5 10 L 16.5 10 M 5 15 L 19 15 M 8.5 20 L 15.5 20" },
            { Icon.KeepEnd, "M 4 5 L 20 5 M 11 10 L 20 10 M 6 15 L 20 15 M 13 20 L 20 20" },
            { Icon.KeepBoth, "M 4 5 L 20 5 M 4 10 L 20 10 M 4 15 L 20 15 M 4 20 L 20 20" },
            { Icon.Info, "O 12 12 9 M 12 11 L 12 16.5 D 12 7.6" },
            { Icon.Warning, "M 12 3.5 L 22 20.5 L 2 20.5 Z M 12 10 L 12 14.8 D 12 17.6" },
            { Icon.Lock, "R 5 11 14 9.5 M 8 11 L 8 8 C 8 5.3 9.7 3.5 12 3.5 C 14.3 3.5 16 5.3 16 8 L 16 11" },
            { Icon.Picture, "R 3.5 5 17 14 M 3.5 16 L 9 10.5 L 14 15.5 L 16.5 13 L 20.5 17 O 15.5 9 1.4" },
            { Icon.Box, "R 4 6 16 12" },
            { Icon.Letter, "M 5 7.5 L 5 5 L 19 5 L 19 7.5 M 12 5 L 12 19 M 9 19 L 15 19" },
            { Icon.Group, "R 3.5 3.5 10 10 R 10.5 10.5 10 10" },
            { Icon.Stamp, "M 5 20 L 19 20 M 5 16.5 L 5 13.5 L 19 13.5 L 19 16.5 Z M 10 13.5 L 10 9.8 C 8.3 8.7 8.3 4 12 4 C 15.7 4 15.7 8.7 14 9.8 L 14 13.5" },
            { Icon.Pages, "R 8 3.5 12 14 M 8 7 L 4 7 L 4 20.5 L 15.5 20.5 L 15.5 17.5" },
            { Icon.Space, "M 4 4.5 L 4 19.5 M 20 4.5 L 20 19.5 M 7.5 17 L 10.5 7.5 L 13.5 17 M 8.5 14 L 12.5 14 M 16 9 L 16 15" },
            { Icon.Rotate, "M 19.5 8 C 17.5 5.2 15 4 12 4 C 7.5 4 4 7.5 4 12 C 4 16.5 7.5 20 12 20 C 15.5 20 18.5 18 19.6 14.8 M 19.8 3.8 L 19.8 8.5 L 15 8.5" },
            { Icon.Mark, "M 6 3.5 L 14.5 3.5 L 19 8 L 19 20.5 L 6 20.5 Z M 14.5 3.5 L 14.5 8 L 19 8 M 9 17 L 15.5 11" }
        };

        public static void Draw(Graphics g, Icon icon, Rectangle at, Color color) { Draw(g, icon, at, color, 1.6f); }

        /// <summary>Draws an icon centred in a rectangle, as large as its shorter side allows.</summary>
        public static void Draw(Graphics g, Icon icon, Rectangle at, Color color, float weight)
        {
            string d;
            if (!Shapes.TryGetValue(icon, out d)) return;
            float size = Math.Min(at.Width, at.Height), k = size / 24f;
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(at.X + (at.Width - size) / 2, at.Y + (at.Height - size) / 2);
            g.ScaleTransform(k, k);
            using (Pen pen = new Pen(color, Math.Max(weight, 1.15f / k)))
            using (Brush brush = new SolidBrush(color))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                string[] t = d.Split(' ');
                using (GraphicsPath path = new GraphicsPath())
                {
                    PointF at0 = PointF.Empty;
                    for (int i = 0; i < t.Length;)
                    {
                        switch (t[i])
                        {
                            case "M":
                                path.StartFigure();
                                at0 = P(t, i + 1);
                                i += 3;
                                break;
                            case "L":
                                path.AddLine(at0, P(t, i + 1));
                                at0 = P(t, i + 1);
                                i += 3;
                                break;
                            case "C":
                                path.AddBezier(at0, P(t, i + 1), P(t, i + 3), P(t, i + 5));
                                at0 = P(t, i + 5);
                                i += 7;
                                break;
                            case "Z":
                                path.CloseFigure();
                                i++;
                                break;
                            case "O":
                                path.StartFigure();
                                path.AddEllipse(N(t[i + 1]) - N(t[i + 3]), N(t[i + 2]) - N(t[i + 3]), 2 * N(t[i + 3]), 2 * N(t[i + 3]));
                                i += 4;
                                break;
                            case "R":
                                path.StartFigure();
                                path.AddRectangle(new RectangleF(N(t[i + 1]), N(t[i + 2]), N(t[i + 3]), N(t[i + 4])));
                                i += 5;
                                break;
                            default:
                                g.FillEllipse(brush, N(t[i + 1]) - 1.1f, N(t[i + 2]) - 1.1f, 2.2f, 2.2f);
                                i += 3;
                                break;
                        }
                    }
                    g.DrawPath(pen, path);
                }
            }
            g.Restore(state);
        }

        private static float N(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }
        private static PointF P(string[] t, int i) { return new PointF(N(t[i]), N(t[i + 1])); }
    }
}
