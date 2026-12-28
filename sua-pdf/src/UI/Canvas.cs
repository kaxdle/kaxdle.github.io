using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SuaPdf.Core;
using Matrix = SuaPdf.Core.Matrix;

namespace SuaPdf.UI
{
    /// <summary>A mouse event with the place on the page it belongs to.</summary>
    internal struct Spot
    {
        public int Page;
        public PointD At;
        public Point Client;
        public MouseButtons Button;
        public int Clicks;
    }

    /// <summary>Shows the pages one below the other. What the mouse does on them is up to the window.</summary>
    internal sealed class Canvas : Control
    {
        internal sealed class Sheet
        {
            /// <summary>Size in points as displayed.</summary>
            public double W, H;

            /// <summary>Place on the desk in pixels at the current zoom.</summary>
            public Rectangle At;

            /// <summary>The part being looked at, and a small picture of everything for quick movements.</summary>
            public Shot Sharp, Rough;
        }

        /// <summary>A document that is not on the screen at the moment, the way it was left.</summary>
        public sealed class Aside
        {
            internal EditSession Session;
            internal Sheet[] Sheets;
            internal double Zoom;
            internal bool Fit, Through;

            /// <summary>The page at the upper edge, and the place on it in parts of its size: the window may have another size later.</summary>
            internal int Page;
            internal double X, Y;

            /// <summary>Gives the pictures back to Windows; they are drawn again when they are needed.</summary>
            public void Forget()
            {
                foreach (Sheet p in Sheets) Canvas.Forget(p);
            }
        }

        private const double Smallest = 0.1, Largest = 16;
        private const int WholePage = 6000000, RoughPage = 700000;

        private readonly VScrollBar down = new VScrollBar();
        private readonly HScrollBar across = new HScrollBar();
        private EditSession session;
        private Painter painter;
        private Sheet[] sheets = new Sheet[0];
        private double zoom = 1;
        private bool fit = true, through, panning;
        private Point scroll, panStart, panScroll;
        private Size desk;

        /// <summary>Drawn over the pages, in client coordinates.</summary>
        public event Action<Graphics> PaintOver;
        public event Action<Spot> SpotDown, SpotMove, SpotUp;

        /// <summary>Scrolled, zoomed or resized.</summary>
        public event Action ViewChanged;

        /// <summary>A new picture of a page has arrived.</summary>
        public event Action<int> Drawn;
        public event Action<int, string> DrawFailed;

        public Canvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            BackColor = Theme.Desk;
            Dock = DockStyle.Fill;
            TabStop = true;
            foreach (ScrollBar s in new ScrollBar[] { down, across })
            {
                s.Visible = false;
                s.TabStop = false;
                s.Cursor = Cursors.Default;
                Controls.Add(s);
            }
            down.ValueChanged += delegate { ScrollTo(scroll.X, down.Value); };
            across.ValueChanged += delegate { ScrollTo(across.Value, scroll.Y); };
        }

        // ---------------------------------------------------------------- document

        public void Open(EditSession s)
        {
            Close();
            session = s;
            sheets = new Sheet[s.PageCount];
            for (int i = 0; i < sheets.Length; i++)
            {
                double w, h;
                s.Doc.Pages[i].DisplaySize(out w, out h);
                sheets[i] = new Sheet { W = w, H = h };
            }
            StartPainter();
            fit = true;
            through = false;
            Arrange();
        }

        private void StartPainter()
        {
            EditSession s = session;
            Painter p = painter = new Painter(s);
            p.Done += delegate(Shot x) { Receive(p, x); };
            p.Failed += delegate(int page, string why)
            {
                Post(delegate { if (painter == p && DrawFailed != null) DrawFailed(page, why); });
            };
        }

        public void Close()
        {
            if (painter != null) painter.Dispose();
            painter = null;
            session = null;
            foreach (Sheet p in sheets) Forget(p);
            sheets = new Sheet[0];
            scroll = Point.Empty;
            Arrange();
        }

        /// <summary>Takes the document off the screen, but keeps what is needed to show it again at once.</summary>
        public Aside PutAside()
        {
            Aside a = new Aside { Session = session, Sheets = sheets, Zoom = zoom, Fit = fit, Through = through };
            for (int i = 0; i < sheets.Length; i++)
                if (!InView(i)) Forget(sheets[i]);
            a.Page = Math.Max(0, Array.FindIndex(sheets, delegate(Sheet p) { return p.At.Bottom > scroll.Y; }));
            Rectangle r = sheets[a.Page].At;
            a.X = (scroll.X - r.X) / (double)r.Width;
            a.Y = (scroll.Y - r.Y) / (double)r.Height;
            sheets = new Sheet[0];
            Close();
            return a;
        }

        public void TakeBack(Aside a)
        {
            Close();
            session = a.Session;
            sheets = a.Sheets;
            zoom = a.Zoom;
            fit = a.Fit;
            through = a.Through;
            StartPainter();
            Arrange(a);
        }

        private static void Forget(Sheet p)
        {
            if (p.Sharp != null) p.Sharp.Dispose();
            if (p.Rough != null) p.Rough.Dispose();
            p.Sharp = p.Rough = null;
        }

        private void Post(Action a)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
                // The window closed in between.
            }
        }

        private void Receive(Painter from, Shot s)
        {
            if (!IsHandleCreated || IsDisposed)
            {
                s.Dispose();
                return;
            }
            Post(delegate
            {
                if (from != painter || s.View.Page >= sheets.Length)
                {
                    s.Dispose();
                    return;
                }
                Sheet p = sheets[s.View.Page];
                bool rough = s.View.Part.Size == s.View.Full && (long)s.View.Full.Width * s.View.Full.Height <= RoughPage && s.View.Full != p.At.Size;
                Shot old = rough ? p.Rough : p.Sharp;
                if (rough) p.Rough = s;
                else p.Sharp = s;
                if (old != null) old.Dispose();
                Invalidate(Seen(s.View.Page));
                Ask();
                if (Drawn != null) Drawn(s.View.Page);
            });
        }

        /// <summary>Text under overlays shows through.</summary>
        public bool Through
        {
            get { return through; }
            set
            {
                if (through == value) return;
                through = value;
                Ask();
            }
        }

        /// <summary>Call when the contents of pages changed.</summary>
        public void Reload() { Ask(); }

        /// <summary>False while the picture of a visible page is older than its contents.</summary>
        public bool UpToDate(int page)
        {
            return page >= sheets.Length || !InView(page) || sheets[page].Sharp == null || sheets[page].Sharp.View.Version == session.Version(page);
        }

        /// <summary>The latest picture of a page and the size the whole page has in it; null when there is none yet.</summary>
        public Bitmap Picture(int page, out Size full, out Rectangle part)
        {
            Shot s = sheets[page].Sharp ?? sheets[page].Rough;
            full = s == null ? Size.Empty : s.View.Full;
            part = s == null ? Rectangle.Empty : s.View.Part;
            return s == null || s.View.Through ? null : s.Image;
        }

        // ---------------------------------------------------------------- layout

        private double Unit { get { return zoom * Theme.Scale * 96 / 72; } }
        private int Gap { get { return Theme.Px(14); } }

        /// <summary>The part of the control not taken by scroll bars.</summary>
        public Rectangle Port
        {
            get { return new Rectangle(0, 0, Math.Max(1, Width - (down.Visible ? down.Width : 0)), Math.Max(1, Height - (across.Visible ? across.Height : 0))); }
        }

        /// <param name="at">Where to go; null stays at the same place.</param>
        private void Arrange(Aside at = null)
        {
            if (sheets.Length > 0 && fit)
            {
                double widest = 0;
                foreach (Sheet p in sheets) widest = Math.Max(widest, p.W);
                double free = Width - SystemInformation.VerticalScrollBarWidth - 2 * Gap;
                zoom = Math.Max(Smallest, Math.Min(2.5, free / (widest * Theme.Scale * 96 / 72)));
            }
            int w = 0, y = Gap;
            foreach (Sheet p in sheets)
            {
                p.At = new Rectangle(0, y, Math.Max(1, (int)Math.Round(p.W * Unit)), Math.Max(1, (int)Math.Round(p.H * Unit)));
                w = Math.Max(w, p.At.Width);
                y += p.At.Height + Gap;
            }
            desk = sheets.Length == 0 ? Size.Empty : new Size(w + 2 * Gap, y);
            bool v = desk.Height > Height, h = desk.Width > Width - (v ? SystemInformation.VerticalScrollBarWidth : 0);
            v |= h && desk.Height > Height - SystemInformation.HorizontalScrollBarHeight;
            down.Visible = v;
            across.Visible = h;
            down.SetBounds(Width - SystemInformation.VerticalScrollBarWidth, 0, SystemInformation.VerticalScrollBarWidth, Height - (h ? SystemInformation.HorizontalScrollBarHeight : 0));
            across.SetBounds(0, Height - SystemInformation.HorizontalScrollBarHeight, Width - (v ? SystemInformation.VerticalScrollBarWidth : 0), SystemInformation.HorizontalScrollBarHeight);
            Rectangle port = Port;
            int room = Math.Max(desk.Width, port.Width);
            foreach (Sheet p in sheets) p.At.X = (room - p.At.Width) / 2;
            Rectangle r = at == null ? Rectangle.Empty : sheets[at.Page].At;
            if (at == null) ScrollTo(scroll.X, scroll.Y);
            else ScrollTo((int)Math.Round(r.X + at.X * r.Width), (int)Math.Round(r.Y + at.Y * r.Height));
            Invalidate();
            Ask();
            if (ViewChanged != null) ViewChanged();
        }

        private void ScrollTo(int x, int y)
        {
            Rectangle port = Port;
            x = Math.Max(0, Math.Min(desk.Width - port.Width, x));
            y = Math.Max(0, Math.Min(desk.Height - port.Height, y));
            bool moved = x != scroll.X || y != scroll.Y;
            scroll = new Point(x, y);
            Set(down, y, desk.Height, port.Height);
            Set(across, x, desk.Width, port.Width);
            if (!moved) return;
            Invalidate();
            Ask();
            if (ViewChanged != null) ViewChanged();
        }

        private static void Set(ScrollBar s, int value, int extent, int port)
        {
            if (!s.Visible) return;
            s.Minimum = 0;
            s.Maximum = Math.Max(0, extent - 1);
            s.LargeChange = Math.Max(1, port);
            s.SmallChange = Theme.Px(40);
            value = Math.Max(0, Math.Min(Math.Max(0, extent - port), value));
            if (s.Value != value) s.Value = value;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Arrange();
        }

        public double Zoom { get { return zoom; } }
        public bool FitsWidth { get { return fit; } }

        public void FitWidth()
        {
            int page = Current;
            fit = true;
            Arrange();
            if (page >= 0) ScrollTo(scroll.X, sheets[page].At.Y - Gap);
        }

        /// <summary>Zooms so that the point under <paramref name="at"/> stays where it is.</summary>
        public void ZoomTo(double z, Point at)
        {
            if (sheets.Length == 0) return;
            z = Math.Max(Smallest, Math.Min(Largest, z));
            int page = Nearest(at);
            Rectangle r = ClientRect(page);
            double fx = (at.X - r.X) / (double)r.Width, fy = (at.Y - r.Y) / (double)r.Height;
            fit = false;
            zoom = z;
            // Settle the layout first, then bring the point back.
            Arrange();
            Rectangle n = sheets[page].At;
            ScrollTo((int)Math.Round(n.X + fx * n.Width - at.X), (int)Math.Round(n.Y + fy * n.Height - at.Y));
        }

        private static readonly double[] Steps = { 0.1, 0.17, 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5, 6, 8, 12, 16 };

        public void ZoomStep(int by)
        {
            double z = zoom;
            if (by > 0) z = Array.Find(Steps, delegate(double s) { return s > zoom * 1.01; });
            else z = Array.FindLast(Steps, delegate(double s) { return s < zoom * 0.99; });
            Rectangle p = Port;
            if (z > 0) ZoomTo(z, new Point(p.Width / 2, p.Height / 2));
        }

        // ---------------------------------------------------------------- places

        public Rectangle ClientRect(int page)
        {
            Rectangle r = sheets[page].At;
            r.Offset(-scroll.X, -scroll.Y);
            return r;
        }

        private Rectangle Seen(int page)
        {
            Rectangle r = ClientRect(page);
            r.Inflate(2, 2);
            r.Intersect(Port);
            return r;
        }

        /// <summary>Page space to client pixels.</summary>
        public Matrix ToClient(int page)
        {
            Sheet p = sheets[page];
            Rectangle r = ClientRect(page);
            return session.Doc.Pages[page].ToDisplay * new Matrix(r.Width / p.W, 0, 0, r.Height / p.H, r.X, r.Y);
        }

        /// <summary>Client pixels per point.</summary>
        public double PixelsPerPoint(int page) { return sheets[page].At.Width / sheets[page].W; }

        private int Nearest(Point c)
        {
            int best = 0;
            double least = double.MaxValue;
            for (int i = 0; i < sheets.Length; i++)
            {
                Rectangle r = ClientRect(i);
                double d = c.Y < r.Y ? r.Y - c.Y : c.Y > r.Bottom ? c.Y - r.Bottom : 0;
                if (d >= least) continue;
                least = d;
                best = i;
            }
            return best;
        }

        /// <summary>The page in the middle of the view, -1 without a document.</summary>
        public int Current { get { return sheets.Length == 0 ? -1 : Nearest(new Point(0, Math.Min(Port.Height / 2, desk.Height / 2))); } }

        public void ShowPage(int page)
        {
            if (page < 0 || page >= sheets.Length) return;
            ScrollTo(scroll.X, sheets[page].At.Y - Gap);
        }

        /// <summary>Scrolls just enough to see a rectangle given in client pixels.</summary>
        public void Reveal(Rectangle r)
        {
            Rectangle p = Rectangle.Inflate(Port, -Theme.Px(24), -Theme.Px(24));
            int dx = r.Left < p.Left || r.Width > p.Width ? r.Left - p.Left : r.Right > p.Right ? r.Right - p.Right : 0;
            int dy = r.Top < p.Top || r.Height > p.Height ? r.Top - p.Top : r.Bottom > p.Bottom ? r.Bottom - p.Bottom : 0;
            if (dx != 0 || dy != 0) ScrollTo(scroll.X + dx, scroll.Y + dy);
        }

        public void ScrollBy(int dx, int dy) { ScrollTo(scroll.X + dx, scroll.Y + dy); }

        // ---------------------------------------------------------------- pictures

        private bool InView(int page) { return Seen(page).Height > 0 && Seen(page).Width > 0; }

        /// <summary>Tells the drawing thread what is missing on the screen.</summary>
        private void Ask()
        {
            if (painter == null) return;
            List<View> want = new List<View>(), later = new List<View>();
            int first = -1, last = -1;
            for (int i = 0; i < sheets.Length; i++)
                if (InView(i))
                {
                    if (first < 0) first = i;
                    last = i;
                }
            if (first < 0) return;
            for (int i = 0; i < sheets.Length; i++)
            {
                if (i < first - 2 || i > last + 2)
                {
                    Forget(sheets[i]);
                    continue;
                }
                bool seen = i >= first && i <= last;
                if (!seen && (i < first - 1 || i > last + 1)) continue;
                Sheet p = sheets[i];
                View v = new View { Page = i, Version = session.Version(i), Full = p.At.Size, Through = through };
                Rectangle whole = new Rectangle(Point.Empty, p.At.Size), need = whole;
                bool big = (long)whole.Width * whole.Height > WholePage;
                v.Part = whole;
                if (big)
                {
                    Rectangle port = Port, r = ClientRect(i);
                    need = Rectangle.Intersect(whole, new Rectangle(-r.X, -r.Y, port.Width, port.Height));
                    v.Part = Rectangle.Intersect(whole, Rectangle.Inflate(need, port.Width / 3, port.Height / 3));
                }
                if ((seen || !big) && !Good(p.Sharp, v, need)) (seen ? want : later).Add(v);
                if (!seen || !big) continue;
                double k = Math.Sqrt((double)RoughPage / ((double)whole.Width * whole.Height));
                v.Full = new Size(Math.Max(1, (int)(whole.Width * k)), Math.Max(1, (int)(whole.Height * k)));
                v.Part = new Rectangle(Point.Empty, v.Full);
                if (p.Rough == null || p.Rough.View.Version != v.Version || p.Rough.View.Through != through) later.Add(v);
            }
            want.AddRange(later);
            painter.Want(want);
        }

        private static bool Good(Shot s, View v, Rectangle need)
        {
            return s != null && s.View.Version == v.Version && s.View.Through == v.Through && s.View.Full == v.Full && s.View.Part.Contains(need);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (sheets.Length > 0)
            {
                for (int i = 0; i < sheets.Length; i++)
                    if (InView(i)) DrawSheet(g, i);
            }
            if (PaintOver != null) PaintOver(g);
            if (down.Visible && across.Visible)
                using (Brush b = new SolidBrush(SystemColors.Control)) g.FillRectangle(b, across.Right, down.Bottom, down.Width, across.Height);
        }

        private void DrawSheet(Graphics g, int page)
        {
            Sheet p = sheets[page];
            Rectangle r = ClientRect(page);
            using (Pen edge = new Pen(Color.FromArgb(196, 201, 210))) g.DrawRectangle(edge, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
            g.FillRectangle(Brushes.White, r);
            Region old = g.Clip;
            g.SetClip(r, CombineMode.Intersect);
            bool exact = p.Sharp != null && p.Sharp.View.Full == r.Size;
            if (p.Rough != null && !(exact && p.Sharp.View.Part.Size == r.Size)) Put(g, p.Rough, r);
            if (p.Sharp != null) Put(g, p.Sharp, r);
            g.Clip = old;
            old.Dispose();
        }

        private static void Put(Graphics g, Shot s, Rectangle r)
        {
            View v = s.View;
            Rectangle src = new Rectangle(Point.Empty, s.Image.Size);
            if (v.Full == r.Size)
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(s.Image, new Rectangle(r.X + v.Part.X, r.Y + v.Part.Y, src.Width, src.Height), src, GraphicsUnit.Pixel);
            }
            else
            {
                float kx = r.Width / (float)v.Full.Width, ky = r.Height / (float)v.Full.Height;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(s.Image, new RectangleF(r.X + v.Part.X * kx, r.Y + v.Part.Y * ky, src.Width * kx, src.Height * ky), src, GraphicsUnit.Pixel);
            }
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }

        // ---------------------------------------------------------------- mouse and keyboard

        private Spot At(MouseEventArgs e, int page)
        {
            Spot s = new Spot { Page = page, Client = e.Location, Button = e.Button, Clicks = e.Clicks };
            Matrix inv;
            if (page >= 0 && ToClient(page).TryInvert(out inv)) s.At = inv.Apply(e.X, e.Y);
            return s;
        }

        private int captured = -1;

        /// <summary>The page under the mouse; while a button is down, the page where it went down.</summary>
        private Spot At(MouseEventArgs e)
        {
            if (sheets.Length == 0) return new Spot { Page = -1, Client = e.Location, Button = e.Button };
            int page = captured >= 0 && captured < sheets.Length ? captured : Nearest(e.Location);
            if (captured < 0 && !Rectangle.Inflate(ClientRect(page), Theme.Px(12), Theme.Px(6)).Contains(e.Location)) page = -1;
            return At(e, page);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Middle)
            {
                panning = true;
                panStart = e.Location;
                panScroll = scroll;
                Cursor = Cursors.SizeAll;
                return;
            }
            Spot s = At(e);
            captured = s.Page;
            if (SpotDown != null) SpotDown(s);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (panning)
            {
                ScrollTo(panScroll.X - e.X + panStart.X, panScroll.Y - e.Y + panStart.Y);
                return;
            }
            if (SpotMove != null) SpotMove(At(e));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Middle)
            {
                panning = false;
                Cursor = Cursors.Default;
                return;
            }
            Spot s = At(e);
            captured = -1;
            if (SpotUp != null) SpotUp(s);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Wheel(e.Delta, e.Location);
        }

        public void Wheel(int delta, Point at)
        {
            if ((ModifierKeys & Keys.Control) != 0)
            {
                ZoomTo(zoom * Math.Pow(1.2, delta / 120.0), at);
                return;
            }
            int lines = SystemInformation.MouseWheelScrollLines;
            int by = (int)Math.Round(delta / 120.0 * (lines < 0 ? Port.Height * 0.9 : Theme.Px(38) * Math.Max(1, lines)));
            if ((ModifierKeys & Keys.Shift) != 0) ScrollBy(-by, 0);
            else ScrollBy(0, -by);
        }

        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Left:
                case Keys.Right:
                    return true;
            }
            return base.IsInputKey(k);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (painter != null) painter.Dispose();
                painter = null;
                foreach (Sheet p in sheets) Forget(p);
            }
            base.Dispose(disposing);
        }
    }
}
