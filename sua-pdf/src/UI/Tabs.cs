using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>The open files side by side. A click shows one; the cross and the middle button close it.</summary>
    internal sealed class Tabs : Flat
    {
        private sealed class Tab
        {
            public string Name, Path;
            public bool Changed;

            /// <summary>As much of the name as there is room for.</summary>
            public string Label;
            public Rectangle At;
        }

        private enum Part
        {
            Nothing,
            Tab,
            Cross,
            Plus,
            Left,
            Right
        }

        private readonly ToolTip tip;
        private List<Tab> tabs = new List<Tab>();
        private Rectangle plus, left, right;
        private int chosen = -1, shift, longest, over = -1, down = -1;
        private Part overPart, downPart;

        public event Action<int> Picked, Closing;
        public event Action Adding;

        public Tabs(ToolTip tip)
        {
            this.tip = tip;
            Height = Theme.Px(33);
            Dock = DockStyle.Top;
            Visible = false;
            Say();
        }

        /// <summary>What a screen reader says.</summary>
        private void Say() { Text = "Các file đang mở: " + string.Join("; ", tabs.ConvertAll(delegate(Tab t) { return t.Name + (t.Changed ? " *" : ""); }).ToArray()); }

        /// <param name="paths">The files, in order.</param>
        /// <param name="changed">Which of them have changes that are not saved.</param>
        public void Fill(List<string> paths, List<bool> changed, int current)
        {
            bool same = current == chosen && paths.Count == tabs.Count;
            for (int i = 0; same && i < tabs.Count; i++) same = tabs[i].Path == paths[i] && tabs[i].Changed == changed[i];
            if (same) return;
            bool show = current != chosen || paths.Count != tabs.Count;
            tabs = new List<Tab>();
            for (int i = 0; i < paths.Count; i++)
            {
                string name = System.IO.Path.GetFileName(paths[i]);
                // Nearly all of them end like this, and the room is better used for what tells them apart.
                if (name.Length > 4 && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = name.Remove(name.Length - 4);
                tabs.Add(new Tab { Name = name, Path = paths[i], Changed = changed[i] });
            }
            chosen = current;
            Say();
            Arrange(show);
        }

        private int Room { get { return left.Width > 0 ? left.X : Width - Theme.Px(8) - plus.Width; } }

        /// <param name="show">Bring the current file into sight.</param>
        private void Arrange(bool show)
        {
            int edge = Theme.Px(8), h = Theme.Px(26), y = Theme.Px(3), least = Theme.Px(124), most = Theme.Px(240), all = 0;
            List<int> wide = tabs.ConvertAll(delegate(Tab t) { return Math.Max(Theme.Px(72), Math.Min(most, Theme.Measure(t.Name, Font).Width + Around(t))); });
            int room = Width - 2 * edge - Theme.Px(32);
            // The longest names give way first.
            for (longest = most; longest > least; longest--)
            {
                all = 0;
                foreach (int w in wide) all += Math.Min(w, longest) + Theme.Px(3);
                if (all <= room) break;
            }
            bool many = longest == least;
            if (many)
            {
                // Not all of them can be seen at once anyway, so the names may as well be readable.
                longest = Theme.Px(170);
                room -= Theme.Px(52);
            }
            all = 0;
            foreach (int w in wide) all += Math.Min(w, longest) + Theme.Px(3);
            int x = edge;
            for (int i = 0; i < tabs.Count; i++)
            {
                int w = Math.Min(wide[i], longest);
                if (show && i == chosen) shift = Math.Max(x + w - edge - room, Math.Min(x - edge, shift));
                tabs[i].At = new Rectangle(x, y, w, h);
                tabs[i].Label = Shorten(tabs[i].Name, w - Around(tabs[i]));
                x += w + Theme.Px(3);
            }
            shift = Math.Max(0, Math.Min(all - room, shift));
            foreach (Tab t in tabs) t.At.X -= shift;
            int end = many ? Width - edge - Theme.Px(30) : x;
            plus = new Rectangle(end, y, Theme.Px(30), h);
            left = many ? new Rectangle(end - Theme.Px(50), y, Theme.Px(24), h) : Rectangle.Empty;
            right = many ? new Rectangle(end - Theme.Px(26), y, Theme.Px(24), h) : Rectangle.Empty;
            Invalidate();
        }

        /// <summary>What a tab needs besides the name.</summary>
        private static int Around(Tab t) { return Theme.Px(t.Changed ? 56 : 44); }

        /// <summary>Leaves out the middle of a long name: numbers and dates that tell files apart are mostly at the end.</summary>
        private string Shorten(string name, int room)
        {
            if (Theme.Measure(name, Font).Width <= room) return name;
            int fits = 0;
            for (int low = 1, high = name.Length - 1; low <= high;)
            {
                int n = (low + high) / 2;
                if (Theme.Measure(Cut(name, n), Font).Width <= room) low = (fits = n) + 1;
                else high = n - 1;
            }
            return Cut(name, fits);
        }

        private static string Cut(string name, int letters)
        {
            int end = letters * 2 / 5;
            return name.Substring(0, letters - end).TrimEnd() + "…" + name.Substring(name.Length - end).TrimStart();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Arrange(true);
        }

        private static Rectangle Cross(Tab t)
        {
            int s = Theme.Px(18);
            return new Rectangle(t.At.Right - s - Theme.Px(5), t.At.Y + (t.At.Height - s) / 2, s, s);
        }

        private Part PartAt(Point p, out int index)
        {
            index = -1;
            if (plus.Contains(p)) return Part.Plus;
            if (left.Contains(p)) return Part.Left;
            if (right.Contains(p)) return Part.Right;
            if (p.X >= Room) return Part.Nothing;
            index = tabs.FindIndex(delegate(Tab t) { return t.At.Contains(p); });
            return index < 0 ? Part.Nothing : Cross(tabs[index]).Contains(p) ? Part.Cross : Part.Tab;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int n;
            Part p = PartAt(e.Location, out n);
            if (p != overPart || n != over)
            {
                overPart = p;
                over = n;
                Cursor = p == Part.Nothing ? Cursors.Default : Cursors.Hand;
                tip.SetToolTip(this, p == Part.Tab ? tabs[n].Path + (tabs[n].Changed ? "\nCó thay đổi chưa lưu" : "") : p == Part.Cross ? "Đóng file này (Ctrl+W)" : p == Part.Plus ? "Mở thêm file (Ctrl+O)" : "");
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            overPart = Part.Nothing;
            over = -1;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            downPart = PartAt(e.Location, out down);
            if (e.Button == MouseButtons.Left && downPart == Part.Tab && down != chosen && Picked != null) Picked(down);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int n;
            Part p = PartAt(e.Location, out n);
            if (p != downPart || n != down) return;
            downPart = Part.Nothing;
            if (e.Button == MouseButtons.Middle ? p == Part.Tab || p == Part.Cross : e.Button == MouseButtons.Left && p == Part.Cross)
            {
                if (Closing != null) Closing(n);
            }
            else if (e.Button != MouseButtons.Left) return;
            else if (p == Part.Plus && Adding != null) Adding();
            else if (p == Part.Left || p == Part.Right) Roll(p == Part.Left ? -1 : 1);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Roll(-Math.Sign(e.Delta));
        }

        private void Roll(int by)
        {
            shift += by * (longest + Theme.Px(3));
            Arrange(false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Region all = g.Clip;
            g.SetClip(new Rectangle(0, 0, Room, Height));
            for (int i = 0; i < tabs.Count; i++) PaintTab(g, i);
            g.Clip = all;
            all.Dispose();
            PaintButton(g, plus, Icon.Plus, Part.Plus, true);
            if (left.Width > 0)
            {
                PaintButton(g, left, Icon.Left, Part.Left, shift > 0);
                PaintButton(g, right, Icon.Right, Part.Right, tabs[tabs.Count - 1].At.Right > Room);
            }
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }

        private void PaintTab(Graphics g, int i)
        {
            Tab t = tabs[i];
            bool on = i == chosen, under = Over && i == over;
            Theme.FillRound(g, t.At, on ? Theme.AccentSoft : under ? Theme.Hover : Theme.Panel, on ? Theme.AccentLine : Theme.Line, 5);
            int x = t.At.X + Theme.Px(10), dot = Theme.Px(6);
            if (t.Changed)
            {
                Theme.FillRound(g, new Rectangle(x, t.At.Y + (t.At.Height - dot) / 2, dot, dot), Theme.Under, Color.Transparent, 3);
                x += Theme.Px(12);
            }
            Rectangle c = Cross(t);
            Theme.Write(g, t.Label, Font, new Rectangle(x, t.At.Y, c.X - x, t.At.Height), on ? Theme.Accent : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (!on && !under) return;
            bool cross = under && overPart == Part.Cross;
            if (cross) Theme.FillRound(g, c, Down ? Theme.AccentLine : Theme.Press, Color.Transparent, 4);
            Icons.Draw(g, Icon.Cross, Rectangle.Inflate(c, -Theme.Px(2), -Theme.Px(2)), cross ? Theme.Text : Theme.Dim, 2f);
        }

        private void PaintButton(Graphics g, Rectangle r, Icon icon, Part part, bool enabled)
        {
            if (Over && enabled && overPart == part) Theme.FillRound(g, r, Down ? Theme.Press : Theme.Hover, Color.Transparent, 5);
            int s = Theme.Px(16);
            Icons.Draw(g, icon, new Rectangle(r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2, s, s), enabled ? Theme.Text : Theme.Off, 2f);
        }
    }
}
