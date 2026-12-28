using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SuaPdf.Core;
using SuaPdf.Render;
using Matrix = SuaPdf.Core.Matrix;

namespace SuaPdf.UI
{
    /// <summary>What the mouse does on the page, what is drawn over it, and writing new text.</summary>
    internal sealed partial class MainForm
    {
        /// <summary>The knob. Those before it are the corners and sides, in the order of <see cref="Stretching"/>.</summary>
        private const int TurnHandle = Stretching.Handles;
        private Point lastClick = new Point(-99, -99);
        private ContextMenuStrip menu;

        /// <summary>How close to something a click has to be, in points.</summary>
        private double Reach(int page) { return Theme.Px(3) / canvas.PixelsPerPoint(page); }

        private static bool Near(Point a, Point b, int pixels) { return Math.Abs(a.X - b.X) <= pixels && Math.Abs(a.Y - b.Y) <= pixels; }

        // ---------------------------------------------------------------- pressing

        private void OnDown(Spot s)
        {
            if (session == null) return;
            Guard(delegate
            {
                if (s.Button == MouseButtons.Left) Press(s);
                else if (s.Button == MouseButtons.Right && tool == Tool.Select && brushLine == null) PressRight(s);
            });
        }

        private void Press(Spot s)
        {
            pressed = dragged = s;
            drag = Drag.None;
            SetHover(null, -1);
            if (s.Page < 0)
            {
                Settle();
                Deselect();
                canvas.Focus();
                return;
            }
            if (tool == Tool.AddText)
            {
                Settle();
                Deselect();
                StartWriting(s);
                return;
            }
            if (tool != Tool.Select || brushLine != null)
            {
                Settle();
                Deselect();
                canvas.Focus();
                drag = Drag.Area;
                return;
            }
            corner = HandleAt(s.Client);
            Settle();
            if (corner >= 0 && chosen.Count == 1)
            {
                if (Locked) TellLocked();
                else drag = corner == TurnHandle ? Drag.Turn : Drag.Scale;
                return;
            }
            PageModel m = session.Model(s.Page);
            List<Layer> here = Picking.At(m, s.At, Reach(s.Page));
            bool more = (ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
            wasChosen = Page == s.Page && chosen.Exists(delegate(Layer l) { return here.Exists(delegate(Layer h) { return h.Is(l); }); });
            if (wasChosen && !more)
            {
                drag = Drag.Press;
                return;
            }
            Layer best = Picking.Best(m, here, canvas.Through);
            if (best == null)
            {
                if (!more) Deselect();
                canvas.Focus();
                drag = Drag.Area;
                return;
            }
            lastSpot = s.At;
            layers = here;
            if (more && Page == s.Page && chosen.Count > 0)
            {
                List<Layer> set = new List<Layer>(chosen);
                if (set.RemoveAll(delegate(Layer l) { return l.Is(best); }) == 0) set.Add(best);
                ChooseMany(m, set);
                return;
            }
            Choose(m, best, -2);
            drag = Drag.Press;
        }

        private void PressRight(Spot s)
        {
            if (s.Page < 0) return;
            Settle();
            PageModel m = session.Model(s.Page);
            List<Layer> here = Picking.At(m, s.At, Reach(s.Page));
            if (Page != s.Page || !chosen.Exists(delegate(Layer l) { return here.Exists(delegate(Layer h) { return h.Is(l); }); }))
            {
                Layer best = Picking.Best(m, here, canvas.Through);
                if (best == null)
                {
                    Deselect();
                    return;
                }
                lastSpot = s.At;
                layers = here;
                Choose(m, best, -2);
            }
            canvas.Focus();
            bool one = chosen.Count == 1, text = one && chosen[0].Line != null;
            if (menu != null) menu.Dispose();
            menu = new ContextMenuStrip { ShowImageMargin = false, Font = Theme.Normal };
            if (one && IsPicture(chosen[0])) menu.Items.Add("Thay ảnh…", null, delegate { Guard(delegate { OnCommand("picture"); }); });
            if (text) menu.Items.Add("Sửa chữ", null, delegate { OpenLineBox(); });
            if (text) menu.Items.Add("Sao chép chữ", null, delegate { CopyText(); });
            if (text) menu.Items.Add("Chép định dạng cho dòng khác", null, delegate { Guard(delegate { OnCommand("brush"); }); });
            if (text) menu.Items.Add("Dàn lại khoảng cách chữ", null, delegate { Guard(delegate { OnCommand("respace"); }); });
            if (text) menu.Items.Add("Đưa lên trên cùng", null, delegate { Guard(delegate { OnCommand("front"); }); });
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Xoá", null, delegate { Delete(); });
            if (one && session.PageCount > 1)
            {
                Layer l = chosen[0];
                int page = Page;
                menu.Items.Add("Xoá ở mọi trang", null, delegate
                {
                    Guard(delegate
                    {
                        if (Locked) TellLocked();
                        else RunEverywhere(l, null, page);
                    });
                });
            }
            menu.Show(canvas, s.Client);
        }

        // ---------------------------------------------------------------- moving

        private void OnMove(Spot s)
        {
            if (session == null) return;
            if (drag == Drag.None)
            {
                Hover(s);
                return;
            }
            dragged = s;
            if (drag == Drag.Press)
            {
                if (Near(s.Client, pressed.Client, Theme.Px(4))) return;
                if (Locked)
                {
                    drag = Drag.None;
                    TellLocked();
                    return;
                }
                if (writing != null)
                {
                    drag = Drag.None;
                    return;
                }
                if (!wasChosen && chosen.Count == 1)
                {
                    if (IsPaper(model, chosen[0]))
                    {
                        // Dragging over it selects what is written there. To move it, it is clicked first.
                        Deselect();
                        drag = Drag.Area;
                        canvas.Invalidate();
                        return;
                    }
                    // Dragging the words of a stamp means the stamp; to move only the words they are clicked first.
                    Layer whole = Picking.Whole(model, layers, chosen[0]);
                    if (whole != chosen[0]) Guard(delegate { Choose(model, whole, -2); });
                    if (chosen.Count == 0) return;
                }
                drag = Drag.Move;
            }
            if (drag == Drag.Area)
            {
                canvas.Invalidate();
                return;
            }
            line.Visible = false;
            Guard(DragTo);
        }

        /// <summary>A colour or picture that lies under the whole page, like the picture of a scanned one.</summary>
        private static bool IsPaper(PageModel m, Layer l)
        {
            if (l.Shape == null) return false;
            RectD page = m.Page.Box, seen = l.Box.Bounds.Intersect(page);
            return !seen.IsEmpty && seen.Width * seen.Height > 0.9 * page.Width * page.Height;
        }

        /// <summary>Shift and Alt take effect at once, not only when the mouse moves again.</summary>
        private void Redrag(KeyEventArgs e)
        {
            if ((e.KeyCode != Keys.ShiftKey && e.KeyCode != Keys.Menu) || (drag != Drag.Move && drag != Drag.Scale && drag != Drag.Turn)) return;
            // Alt alone would take the keyboard to the menu of the window.
            e.Handled = true;
            Guard(DragTo);
        }

        private void DragTo()
        {
            bool shift = (ModifierKeys & Keys.Shift) != 0, free = (ModifierKeys & Keys.Alt) != 0;
            Quad box = chosen[0].Box;
            guides.Clear();
            if (drag == Drag.Move)
            {
                kind = "Di chuyển";
                PointD by = dragged.At - pressed.At;
                if (shift)
                {
                    // Straight along the page, whichever way is closer.
                    Point a = pressed.Client, b = dragged.Client;
                    Matrix inv;
                    if (canvas.ToClient(Page).TryInvert(out inv)) by = Math.Abs(b.X - a.X) > Math.Abs(b.Y - a.Y) ? inv.ApplyVector(b.X - a.X, 0) : inv.ApplyVector(0, b.Y - a.Y);
                }
                double reach = Theme.Px(6) / canvas.PixelsPerPoint(Page);
                if (!free && chosen.Count == 1 && chosen[0].Line != null) by = Snapping.Adjust(model, chosen[0].Line, by, reach, reach, Edge.Auto, guides);
                change.Move = Matrix.Translate(by.X, by.Y);
            }
            else if (drag == Drag.Scale)
            {
                kind = "Đổi cỡ";
                change.Move = Stretching.By(chosen[0], corner, dragged.At - pressed.At, shift, out box);
                if (chosen[0].Line == null) side.Details = About(box);
            }
            else
            {
                kind = "Xoay";
                PointD c = box.Center, a = pressed.At - c, b = dragged.At - c;
                double turn = Math.Atan2(a.Cross(b), a.Dot(b)) * 180 / Math.PI, was = ShownAngle(chosen[0]), to = was + turn;
                double step = shift ? 15 : 45, straight = Math.Round(to / step) * step;
                if (shift || (!free && Math.Abs(to - straight) < 2)) to = straight;
                change.Move = Matrix.RotateAt(to - was, c);
                side.AngleBox.Value = Math.Round(to > 180 ? to - 360 : to <= -180 ? to + 360 : to, 1);
            }
            outlines = drag == Drag.Scale ? new List<Quad> { box } : chosen.ConvertAll(delegate(Layer l) { return l.Box.Transform(change.Move); });
            stale = true;
            if (!soon.Enabled) soon.Start();
            canvas.Invalidate();
        }

        private void Hover(Spot s)
        {
            if (s.Page < 0 || writing != null)
            {
                SetHover(null, -1);
                canvas.Cursor = tool == Tool.Select && brushLine == null ? Cursors.Default : Cursors.Cross;
                return;
            }
            if (tool != Tool.Select) return;
            int h = HandleAt(s.Client);
            if (h >= 0)
            {
                SetHover(null, -1);
                canvas.Cursor = h == TurnHandle ? Cursors.Hand : CursorFor(h);
                return;
            }
            PageModel m = session.ModelIfReady(s.Page);
            if (m == null) return;
            List<Layer> here = Picking.At(m, s.At, Reach(s.Page));
            bool on = Page == s.Page && outlines.Exists(delegate(Quad q) { return q.Contains(s.At); });
            Layer best = brushLine != null ? here.Find(delegate(Layer l) { return l.Line != null; }) : Picking.Best(m, here, canvas.Through);
            SetHover(best, s.Page);
            canvas.Cursor = brushLine != null ? Cursors.Cross : on ? Cursors.SizeAll : best == null ? Cursors.Default : best.Line != null ? Cursors.IBeam : Cursors.Hand;
        }

        private void SetHover(Layer l, int page)
        {
            if (l == null ? hover == null : l.Is(hover) && page == hoverPage) return;
            hover = l;
            hoverPage = l == null ? -1 : page;
            canvas.Invalidate();
        }

        /// <summary>Points the way that a corner or side can be pulled.</summary>
        private Cursor CursorFor(int h)
        {
            Quad f = OnScreen(outlines[0]);
            PointD at = Stretching.Place(h), u = f.P1 - f.P0, v = f.P3 - f.P0;
            PointD d = u * ((2 * at.X - 1) / Math.Max(1, u.Length)) + v * ((2 * at.Y - 1) / Math.Max(1, v.Length));
            double x = Math.Abs(d.X), y = Math.Abs(d.Y);
            return x > 2.4 * y ? Cursors.SizeWE : y > 2.4 * x ? Cursors.SizeNS : d.X * d.Y > 0 ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }

        // ---------------------------------------------------------------- letting go

        private void OnUp(Spot s)
        {
            if (session == null)
            {
                if (s.Button == MouseButtons.Left) OpenDialog();
                return;
            }
            if (s.Button != MouseButtons.Left) return;
            Drag d = drag;
            drag = Drag.None;
            Guard(delegate
            {
                if (d == Drag.Press) ClickOn(s);
                else if (d == Drag.Area) FinishArea(s);
                else if (d != Drag.None)
                {
                    guides.Clear();
                    Settle();
                    canvas.Focus();
                    canvas.Invalidate();
                }
            });
        }

        private void ClickOn(Spot s)
        {
            bool again = wasChosen && Near(s.Client, lastClick, Theme.Px(5));
            lastClick = s.Client;
            lastSpot = s.At;
            if (Page < 0 || chosen.Count == 0) return;
            layers = Picking.At(model, s.At, Reach(Page));
            Layer now = chosen[0];
            if (wasChosen)
            {
                // Clicking the same spot again goes one layer down.
                if (again && layers.Count > 1) now = Picking.Next(layers, chosen[0]);
                else if (chosen.Count > 1) now = Picking.Best(model, layers, canvas.Through) ?? now;
            }
            if (now.Is(chosen[0]) && chosen.Count == 1)
            {
                ShowSelection();
                if (now.Line == null) canvas.Focus();
                else ShowLineBox(Picking.CaretFor(now.Line, s.At));
                return;
            }
            List<Layer> all = layers;
            Choose(model, now, now.Line == null ? -1 : Picking.CaretFor(now.Line, s.At));
            layers = all;
            ShowSelection();
        }

        private Rectangle AreaRect() { return Rectangle.FromLTRB(Math.Min(pressed.Client.X, dragged.Client.X), Math.Min(pressed.Client.Y, dragged.Client.Y), Math.Max(pressed.Client.X, dragged.Client.X), Math.Max(pressed.Client.Y, dragged.Client.Y)); }

        private void FinishArea(Spot s)
        {
            dragged = s;
            canvas.Invalidate();
            Rectangle r = Rectangle.Intersect(AreaRect(), canvas.ClientRect(pressed.Page));
            PageModel m = session.Model(pressed.Page);
            bool click = Near(pressed.Client, s.Client, Theme.Px(4));
            if (brushLine != null)
            {
                Layer one = click ? Picking.At(m, s.At, Reach(s.Page)).Find(delegate(Layer l) { return l.Line != null; }) : null;
                CopyFormat(m, click ? one == null ? new List<Layer>() : new List<Layer> { one } : Picking.Inside(m, ToPage(pressed.Page, r)));
                return;
            }
            if (click)
            {
                lastClick = s.Client;
                return;
            }
            Quad area = ToPage(pressed.Page, r);
            if (tool == Tool.Select)
            {
                List<Layer> list = Picking.Inside(m, area);
                // A few words on a background: the words are meant.
                if (list.Exists(delegate(Layer l) { return l.Line != null && !l.Line.Invisible; })) list.RemoveAll(delegate(Layer l) { return l.Line != null && l.Line.Invisible; });
                if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0 && Page == pressed.Page)
                    foreach (Layer l in chosen)
                        if (!list.Exists(delegate(Layer x) { return x.Is(l); })) list.Add(l);
                layers = new List<Layer>();
                ChooseMany(m, list);
                return;
            }
            if (tool == Tool.Erase)
            {
                int n = 0;
                session.Do(m, "Xoá chữ trong vùng", delegate(PageEditor e) { n = e.EraseText(delegate(PointD p) { return area.Contains(p); }); });
                canvas.Reload();
                Use(Tool.Select);
                notice.Tell(Mood.Info, n > 0 ? "Đã xoá " + n + " ký tự." : "Không có chữ nào trong vùng này. Nếu trang là ảnh quét thì dùng “Che vùng”.");
                return;
            }
            int page = pressed.Page, color = Around(page, r);
            if ((ModifierKeys & Keys.Alt) == 0) area = ToPage(page, r = Whole(page, r, color));
            Writing over = InsteadOf(page, r, area, color);
            session.Do(m, "Che vùng", delegate(PageEditor e) { e.AddCover(area, color); });
            canvas.Reload();
            Use(Tool.Select);
            m = session.Model(pressed.Page);
            ShapeItem top = null;
            foreach (ShapeItem x in m.Shapes)
                if (x.Kind == ShapeKind.Path && (top == null || x.Z > top.Z)) top = x;
            if (top == null) return;
            lastSpot = area.Center;
            layers = Picking.At(m, lastSpot, 0);
            Choose(m, new Layer(top), -2);
            if (over == null) return;
            notice.Tell(Mood.Info, "Đã che. Muốn viết chữ khác thế vào chỗ này?", "Viết chữ", delegate
            {
                Guard(delegate
                {
                    Settle();
                    Deselect();
                    model = session.Model(page);
                    BeginWriting(over);
                });
            }, null, null);
        }

        /// <summary>
        /// Moves the sides of an area to the next gap where they cut through letters: out when only a little of
        /// the letters is outside, in when only a little is inside, and not at all for anything larger.
        /// </summary>
        private Rectangle Whole(int page, Rectangle r, int paper)
        {
            int left = Gap(page, paper, delegate(int i) { return new Rectangle(r.Left - i - 1, r.Top, 1, r.Height); });
            int right = Gap(page, paper, delegate(int i) { return new Rectangle(r.Right + i, r.Top, 1, r.Height); });
            int up = Gap(page, paper, delegate(int i) { return new Rectangle(r.Left, r.Top - i - 1, r.Width, 1); });
            int down = Gap(page, paper, delegate(int i) { return new Rectangle(r.Left, r.Bottom + i, r.Width, 1); });
            Rectangle n = Rectangle.FromLTRB(r.Left - left, r.Top - up, r.Right + right, r.Bottom + down);
            return n.Width < 3 || n.Height < 3 ? r : Rectangle.Intersect(n, canvas.ClientRect(page));
        }

        /// <summary>Pixels from a side to the nearest blank row or column, outwards if possible; 0 when there is none close by.</summary>
        private int Gap(int page, int paper, Func<int, Rectangle> strip)
        {
            int most = Math.Max(3, (int)(5 * canvas.PixelsPerPoint(page)));
            for (int i = 0; i <= most; i++)
                if (Blank(page, strip(i), paper)) return i;
            for (int i = 1; i <= most * 2 / 3; i++)
                if (Blank(page, strip(-i), paper)) return -i;
            return 0;
        }

        private bool Blank(int page, Rectangle strip, int paper)
        {
            bool blank = true;
            Pick(page, strip, delegate(int x, int y, int c) { blank &= Math.Abs(Light(c) - Light(paper)) < 40; });
            return blank;
        }

        /// <summary>Text to write in place of what an area shows, with the same look; null when the area is blank.</summary>
        private Writing InsteadOf(int page, Rectangle r, Quad area, int paper)
        {
            // Words of the document say themselves how they are written. The first line in the area counts.
            TextLine like = null;
            double from = 0, highest = double.MaxValue;
            Matrix client = canvas.ToClient(page), inv;
            foreach (TextLine l in session.Model(page).Lines)
            {
                if (l.Hidden || l.Covered || l.Invisible || l.Vertical) continue;
                int first = l.Clusters.FindIndex(delegate(Cluster c) { return !c.IsGap && c.Text.Trim().Length > 0 && area.Contains(l.At((c.S0 + c.S1) / 2, (l.Ascent + l.Descent) / 2)); });
                if (first < 0) continue;
                double y = client.Apply(l.At(l.Clusters[first].S0, 0)).Y;
                if (y >= highest) continue;
                highest = y;
                like = l;
                from = l.Clusters[first].S0;
            }
            if (like != null)
            {
                FontFace similar = session.Fonts.FindSimilar(like.Font, "aệ");
                return new Writing
                {
                    Angle = like.Angle,
                    Size = Math.Round(like.Size * 4) / 4,
                    Color = like.Color.Argb & 0xFFFFFF,
                    Family = similar == null ? "" : similar.Family,
                    Bold = like.Font.Bold,
                    Italic = like.Font.Italic,
                    At = like.At(from, 0)
                };
            }

            // On a scan only the picture can tell.
            double left, foot, size;
            int color = Written(page, r, paper), contrast = Light(color) - Light(paper);
            if (Math.Abs(contrast) < 60 || !client.TryInvert(out inv)) return null;
            float[,] ink = new float[r.Height, r.Width];
            Pick(page, r, delegate(int x, int y, int c) { ink[y - r.Top, x - r.Left] = Math.Max(0, Math.Min(1, (Light(c) - Light(paper)) / (float)contrast)); }, int.MaxValue);
            size = InkLine.Measure(ink, out left, out foot) / canvas.PixelsPerPoint(page);
            if (size <= 0) return null;
            FontFace face = session.Fonts.Find("Times New Roman", false, false) ?? session.Fonts.FindGeneric(false, true, false, false, "aệ");
            return new Writing
            {
                Angle = session.Model(page).Page.Rotate,
                Size = Math.Max(4, Math.Round(size * 2) / 2),
                Color = color,
                Family = face == null ? "" : face.Family,
                At = inv.Apply(r.Left + left, r.Top + foot)
            };
        }

        private Quad ToPage(int page, Rectangle r)
        {
            Matrix inv;
            if (!canvas.ToClient(page).TryInvert(out inv)) inv = Matrix.Identity;
            return new Quad(inv.Apply(r.Left, r.Bottom), inv.Apply(r.Right, r.Bottom), inv.Apply(r.Right, r.Top), inv.Apply(r.Left, r.Top));
        }

        // ---------------------------------------------------------------- colours of the picture

        /// <summary>The prevailing colour just outside an area of the page: that of the paper.</summary>
        private int Around(int page, Rectangle client)
        {
            List<int> ring = new List<int>();
            Rectangle r = Rectangle.Inflate(client, 3, 3);
            Pick(page, r, delegate(int x, int y, int c) { if (x < r.X + 2 || y < r.Y + 2 || x >= r.Right - 2 || y >= r.Bottom - 2) ring.Add(c); });
            return Common(ring, 0xFFFFFF);
        }

        /// <summary>The colour of the writing in an area: the darkest pixels when they stand out from the paper, else the lightest.</summary>
        private int Written(int page, Rectangle client, int paper)
        {
            List<int> all = new List<int>();
            Pick(page, client, delegate(int x, int y, int c) { all.Add(c); });
            all.Sort(delegate(int a, int b) { return Light(a).CompareTo(Light(b)); });
            int few = all.Count / 50, n = Math.Max(1, all.Count / 25);
            if (all.Count == 0) return 0;
            if (Light(paper) - Light(all[few]) >= 60) return Common(all.GetRange(0, n), 0);
            return Light(all[all.Count - 1 - few]) - Light(paper) >= 60 ? Common(all.GetRange(all.Count - n, n), 0) : 0;
        }

        private static int Light(int c) { return (((c >> 16) & 255) * 299 + ((c >> 8) & 255) * 587 + (c & 255) * 114) / 1000; }

        /// <summary>Average of the most crowded group of similar colours.</summary>
        private static int Common(List<int> colors, int otherwise)
        {
            Dictionary<int, long[]> groups = new Dictionary<int, long[]>();
            long[] best = null;
            foreach (int c in colors)
            {
                int k = ((c >> 20) & 15) << 8 | ((c >> 12) & 15) << 4 | ((c >> 4) & 15);
                long[] g;
                if (!groups.TryGetValue(k, out g)) groups[k] = g = new long[4];
                g[0]++;
                g[1] += (c >> 16) & 255;
                g[2] += (c >> 8) & 255;
                g[3] += c & 255;
                if (best == null || g[0] > best[0]) best = g;
            }
            return best == null ? otherwise : (int)(best[1] / best[0]) << 16 | (int)(best[2] / best[0]) << 8 | (int)(best[3] / best[0]);
        }

        /// <summary>Visits the pixels of the page inside a client rectangle, or a grid of them when there are many.</summary>
        private void Pick(int page, Rectangle client, Action<int, int, int> see, int most = 20000)
        {
            Size full;
            Rectangle part, at = canvas.ClientRect(page);
            Bitmap b = canvas.Picture(page, out full, out part), own = null;
            if (b == null)
            {
                // The screen shows what lies below, in other colours, or nothing yet.
                full = at.Size;
                part = Rectangle.Intersect(new Rectangle(client.X - at.X, client.Y - at.Y, client.Width, client.Height), new Rectangle(Point.Empty, full));
                b = own = part.IsEmpty ? null : Plain(page, full, part);
                if (b == null) return;
            }
            double kx = full.Width / (double)at.Width, ky = full.Height / (double)at.Height;
            int step = Math.Max(1, (int)Math.Sqrt((double)client.Width * client.Height / most));
            for (int y = client.Top; y < client.Bottom; y += step)
                for (int x = client.Left; x < client.Right; x += step)
                {
                    int px = (int)((x - at.X) * kx) - part.X, py = (int)((y - at.Y) * ky) - part.Y;
                    if (px >= 0 && py >= 0 && px < b.Width && py < b.Height) see(x, y, b.GetPixel(px, py).ToArgb() & 0xFFFFFF);
                }
            if (own != null) own.Dispose();
        }

        /// <summary>Part of a page the way it looks to everyone else; null when it cannot be drawn.</summary>
        private Bitmap Plain(int page, Size full, Rectangle part)
        {
            try
            {
                int version;
                using (PagePicture p = new PagePicture(session.PageFile(page, out version), null)) return p.Draw(full, part);
            }
            catch (PdfException)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- writing

        private void StartWriting(Spot s)
        {
            if (Locked)
            {
                TellLocked();
                return;
            }
            model = session.Model(s.Page);
            Matrix inv;
            if (!model.Page.ToDisplay.TryInvert(out inv)) return;
            // Look like the closest text on the page.
            TextLine like = null;
            double near = double.MaxValue;
            foreach (TextLine l in model.Lines)
            {
                if (l.Hidden || l.Invisible || l.Vertical) continue;
                double x = Math.Max(l.Start, Math.Min(l.End, (s.At - l.Origin).Dot(l.U))), d = (l.At(x, 0) - s.At).Length;
                if (d >= near) continue;
                near = d;
                like = l;
            }
            Writing w = new Writing { Angle = model.Page.Rotate };
            if (like != null)
            {
                w.Size = Math.Round(like.Size * 2) / 2;
                w.Color = like.Color.Argb & 0xFFFFFF;
                if (Light(w.Color) > 200) w.Color = 0;
            }
            FontFace face = like == null ? session.Fonts.Find("Times New Roman", false, false) ?? session.Fonts.FindGeneric(false, true, false, false, "aệ") : session.Fonts.FindSimilar(like.Font, "aệ");
            w.Family = face == null ? "" : face.Family;
            w.At = s.At + inv.ApplyVector(0, 0.35 * w.Size);
            BeginWriting(w);
        }

        private void BeginWriting(Writing w)
        {
            writing = w;
            SetFace();
            lastSpot = w.At;
            ShowSelection();
            line.Open("", 0, 0, true);
            PlaceLineBox();
            notice.Clear();
        }

        private void SetFace()
        {
            writing.Face = session.Fonts.Find(writing.Family, writing.Bold, writing.Italic) ?? session.Fonts.FindGeneric(false, true, writing.Bold, writing.Italic, "aệ");
        }

        /// <summary>
        /// What someone sees on a scanned page is a picture; the text behind it is invisible. Changing it means
        /// covering the old words and writing new ones over them, as close to the old look as possible.
        /// </summary>
        private Writing OverScan(PageModel m, TextLine l)
        {
            Writing w = new Writing { Over = l, Text = l.Text, Angle = l.Angle };
            double from, to;
            if (!l.Ink(out from, out to)) from = to = l.Start;
            w.At = l.At(from, 0);
            Rectangle r = Rectangle.Round(ToRect(l.Slice(from, to), m.Page.Index));
            w.Paper = Around(m.Page.Index, r);
            w.Color = Written(m.Page.Index, r, w.Paper);
            FontFace face = session.Fonts.Find("Times New Roman", false, false) ?? session.Fonts.FindGeneric(false, true, false, false, "aệ");
            w.Family = face == null ? "" : face.Family;
            w.Face = face;
            double natural = 0;
            if (face != null)
                foreach (char c in l.Text.Trim())
                {
                    double a = face.WidthOf(c);
                    natural += double.IsNaN(a) ? 0.5 : a;
                }
            w.Size = natural <= 0 ? l.Size : Math.Max(0.7 * l.Size, Math.Min(1.3 * l.Size, (to - from) / natural));
            w.Size = Math.Round(w.Size * 4) / 4;
            return w;
        }

        private RectangleF ToRect(Quad q, int page)
        {
            RectD r = q.Transform(canvas.ToClient(page)).Bounds;
            return RectangleF.FromLTRB((float)r.X0, (float)r.Y0, (float)r.X1, (float)r.Y1);
        }

        private void Rewrite(Action set)
        {
            if (Locked)
            {
                TellLocked();
                return;
            }
            set();
            writing.Started = true;
            stale = true;
            soon.Start();
        }

        private void ShowWriting()
        {
            Writing w = writing;
            outlines = new List<Quad>();
            if (w.Face == null || (w.Over == null && w.Text.Trim().Length == 0) || (w.Over != null && !w.Started))
            {
                session.Drop();
                if (w.Over != null) outlines.Add(w.Over.Box);
            }
            else
            {
                kind = w.Over != null ? "Viết đè lên ảnh quét" : "Thêm chữ";
                result = session.Preview(model, delegate(PageEditor e)
                {
                    if (w.Over != null) CoverScan(e, w);
                    if (w.Text.Trim().Length > 0) e.AddText(w.At, w.Angle, w.Text, w.Face, w.Size, w.Color, w.Alpha, 1.25);
                });
                Matrix turn = Matrix.RotateAt(w.Angle, w.At);
                string[] rows = w.Text.Replace("\r", "").Split('\n');
                for (int i = 0; i < rows.Length; i++)
                {
                    double wide = 0;
                    foreach (char c in rows[i])
                    {
                        double a = w.Face.WidthOf(c);
                        wide += (double.IsNaN(a) ? 0.5 : a) * w.Size;
                    }
                    double y = w.At.Y - i * 1.25 * w.Size;
                    if (wide > 0) outlines.Add(Quad.FromRect(new RectD(w.At.X, y - 0.22 * w.Size, w.At.X + wide, y + 0.88 * w.Size), turn));
                }
            }
            canvas.Reload();
            canvas.Invalidate();
            if (line.Visible)
            {
                line.Tell(result == null || result.Notes.Count == 0 ? null : Said(result.Notes), true);
                PlaceLineBox();
            }
            UpdateBar();
        }

        /// <summary>Takes a scanned line away: the picture of it and the invisible text that goes with it.</summary>
        private static void CoverScan(PageEditor e, Writing w)
        {
            TextLine l = w.Over;
            double from, to, pad = 0.06 * l.Size;
            if (!l.Ink(out from, out to)) from = to = l.Start;
            e.DeleteLine(l);
            e.AddCover(new Quad(l.At(from - pad, l.Descent - pad), l.At(to + pad, l.Descent - pad), l.At(to + pad, l.Ascent + pad), l.At(from - pad, l.Ascent + pad)), w.Paper);
        }

        private void SettleWriting()
        {
            bool made = session.HasPending;
            if (made) session.Keep(kind);
            bool fresh = writing.Over == null;
            writing = null;
            result = null;
            chosen = new List<Layer>();
            Deselect();
            if (fresh && made)
            {
                tool = Tool.Select;
                canvas.Cursor = Cursors.Default;
            }
            UpdateBar();
        }

        // ---------------------------------------------------------------- drawing over the page

        /// <summary>The box of something in client pixels, a little larger so that the letters stay free.</summary>
        private Quad OnScreen(Quad q) { return q.Transform(canvas.ToClient(Page)).Grow(Theme.Px(3)); }

        private static PointF[] Corners(Quad q) { return new[] { ToF(q.P0), ToF(q.P1), ToF(q.P2), ToF(q.P3) }; }

        private static PointF ToF(PointD p) { return new PointF((float)p.X, (float)p.Y); }

        /// <summary>
        /// Where the selection can be taken hold of, by number. A handle that has no use, or that would be in the way
        /// because the selection is so small on the screen, is missing.
        /// </summary>
        private Dictionary<int, PointD> Handles()
        {
            Dictionary<int, PointD> all = new Dictionary<int, PointD>();
            if (chosen.Count != 1 || outlines.Count != 1 || writing != null || Locked) return all;
            Quad f = OnScreen(outlines[0]);
            Matrix unit = f.FromUnit;
            double wide = (f.P1 - f.P0).Length, high = (f.P3 - f.P0).Length, least = Math.Min(wide, high);
            // Letters do not get distorted. A rule has hardly any room for more than its two ends.
            bool text = chosen[0].Line != null, rule = !text && least < Theme.Px(14) && Math.Max(wide, high) >= Theme.Px(28);
            for (int i = 0; i < Stretching.Handles; i++)
            {
                double side = i % 2 == 0 ? wide : high;
                if (i < Stretching.Corners ? !rule : rule ? side == least : !text && side >= Theme.Px(30)) all[i] = unit.Apply(Stretching.Place(i));
            }
            // An annotation is always upright.
            if (text || chosen[0].Shape.Kind != ShapeKind.Annotation) all[TurnHandle] = (f.P2 + f.P3) * 0.5 + (f.P3 - f.P0) * (Theme.Px(20) / Math.Max(1e-3, high));
            return all;
        }

        private int HandleAt(Point p)
        {
            Dictionary<int, PointD> all = Handles();
            if (all.Count == 0) return -1;
            Quad f = OnScreen(outlines[0]);
            // Between the corners of something small there has to be room left to take hold of the thing itself.
            double small = Math.Min((f.P1 - f.P0).Length, (f.P3 - f.P0).Length), near = double.MaxValue;
            // Other lines are close to a line of text, and a click there has to reach them.
            double most = Theme.Px(chosen[0].Line != null ? 6 : 8);
            double reach = all.ContainsKey(0) ? Math.Min(most, Math.Max(Theme.Px(3), small / 3)) : Theme.Px(6);
            int best = -1;
            foreach (KeyValuePair<int, PointD> h in all)
            {
                double d = Math.Max(Math.Abs(p.X - h.Value.X), Math.Abs(p.Y - h.Value.Y));
                if (d > (h.Key == TurnHandle ? Theme.Px(8) : reach) || d >= near) continue;
                near = d;
                best = h.Key;
            }
            return best;
        }

        private void PaintOver(Graphics g)
        {
            if (session == null)
            {
                Welcome(g);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover != null && hoverPage < session.PageCount && !(hoverPage == Page && chosen.Exists(delegate(Layer l) { return l.Is(hover); })))
            {
                Quad q = hover.Box.Transform(canvas.ToClient(hoverPage));
                Color c = hover.Covered ? Theme.Under : Theme.Accent;
                using (Pen p = new Pen(Color.FromArgb(150, c), Theme.Px(1))) g.DrawPolygon(p, new[] { ToF(q.P0), ToF(q.P1), ToF(q.P2), ToF(q.P3) });
                // Not for backgrounds, or the whole page would change colour whenever the mouse leaves the text.
                RectangleF seen = RectangleF.Intersect(canvas.Port, ToRect(hover.Box, hoverPage));
                if (seen.Width * seen.Height < 0.4f * canvas.Port.Width * canvas.Port.Height)
                    using (Brush b = new SolidBrush(Color.FromArgb(18, c))) g.FillPolygon(b, new[] { ToF(q.P0), ToF(q.P1), ToF(q.P2), ToF(q.P3) });
            }
            if (Page >= 0 && outlines.Count > 0)
            {
                bool under = chosen.Count == 1 && chosen[0].Line != null && (chosen[0].Covered || chosen[0].Line.Covered);
                Color c = under ? Theme.Under : Theme.Accent;
                using (Pen p = new Pen(c, Theme.Scale * 1.3f))
                {
                    foreach (Quad q in outlines) g.DrawPolygon(p, Corners(OnScreen(q)));
                    DrawHandles(g, p);
                }
            }
            if (guides.Count > 0 && Page >= 0)
            {
                Matrix m = canvas.ToClient(Page);
                using (Pen p = new Pen(Color.FromArgb(219, 39, 119), Theme.Px(1)) { DashStyle = DashStyle.Dash })
                    foreach (PointD[] a in guides) g.DrawLine(p, ToF(m.Apply(a[0])), ToF(m.Apply(a[1])));
            }
            if (drag == Drag.Area && !Near(pressed.Client, dragged.Client, Theme.Px(3)))
            {
                Rectangle r = AreaRect();
                using (Brush b = new SolidBrush(Color.FromArgb(28, Theme.Accent))) g.FillRectangle(b, r);
                using (Pen p = new Pen(Theme.Accent, Theme.Px(1)) { DashStyle = DashStyle.Dash }) g.DrawRectangle(p, r);
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        private void DrawHandles(Graphics g, Pen p)
        {
            foreach (KeyValuePair<int, PointD> h in Handles())
            {
                PointF c = ToF(h.Value);
                float r = Theme.Px(h.Key == TurnHandle ? 5 : 3.5);
                if (h.Key == TurnHandle)
                {
                    Quad f = OnScreen(outlines[0]);
                    g.DrawLine(p, ToF((f.P2 + f.P3) * 0.5), c);
                    g.FillEllipse(Brushes.White, c.X - r, c.Y - r, 2 * r, 2 * r);
                    g.DrawEllipse(p, c.X - r, c.Y - r, 2 * r, 2 * r);
                    continue;
                }
                g.FillRectangle(Brushes.White, c.X - r, c.Y - r, 2 * r, 2 * r);
                g.DrawRectangle(p, c.X - r, c.Y - r, 2 * r, 2 * r);
            }
        }

        private void Welcome(Graphics g)
        {
            Rectangle r = canvas.Port;
            int w = Math.Min(Theme.Px(420), r.Width - Theme.Px(40)), h = Theme.Px(230);
            Rectangle box = new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Theme.Round(box, Theme.Px(12)))
            using (Pen p = new Pen(Color.FromArgb(176, 184, 197), Theme.Px(1.6)) { DashStyle = DashStyle.Dash })
            {
                g.FillPath(Brushes.White, path);
                g.DrawPath(p, path);
            }
            int icon = Theme.Px(64);
            Icons.Draw(g, UI.Icon.Mark, new Rectangle(box.X + (w - icon) / 2, box.Y + Theme.Px(30), icon, icon), Theme.Accent, 1.1f);
            g.SmoothingMode = SmoothingMode.Default;
            Theme.Write(g, "Kéo file PDF thả vào đây", Theme.Title, new Rectangle(box.X, box.Y + Theme.Px(108), w, Theme.Px(34)), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Theme.Write(g, "hoặc bấm vào đây để chọn file", Theme.Normal, new Rectangle(box.X, box.Y + Theme.Px(144), w, Theme.Px(22)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Theme.Write(g, "Mọi việc làm trên máy này, không gửi gì lên mạng.", Theme.Small, new Rectangle(box.X, box.Y + Theme.Px(184), w, Theme.Px(20)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
