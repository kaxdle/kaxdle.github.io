using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>
    /// Base of the hand drawn controls. They never take the keyboard focus, so the text box in which the
    /// user is typing keeps it while buttons are clicked.
    /// </summary>
    internal abstract class Flat : Control
    {
        protected bool Over, Down;

        protected Flat()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, false);
            Font = Theme.Normal;
            BackColor = Theme.Panel;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Over = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Over = Down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Down = true;
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }
    }

    internal sealed class FlatButton : Flat
    {
        private bool on;
        public Icon Icon;

        /// <summary>Filled with the accent colour: the main thing to do.</summary>
        public bool Primary;

        /// <summary>No border until the mouse is over it.</summary>
        public bool Quiet;
        public Color Ink = Color.Empty;

        /// <summary>Shown as switched on.</summary>
        public bool On
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Invalidate();
            }
        }

        public FlatButton(Icon icon, string text, Action click)
        {
            Icon = icon;
            Text = text;
            Height = Theme.Px(30);
            Cursor = Cursors.Hand;
            Click += delegate { click(); };
        }

        /// <summary>Width that fits the icon and the text.</summary>
        public int Fit
        {
            get
            {
                int w = Theme.Px(Icon == Icon.None ? 24 : 16);
                if (Icon != Icon.None) w += Theme.Px(18);
                if (Text.Length > 0) w += Theme.Measure(Text, Font).Width + Theme.Px(Icon == Icon.None ? 0 : 6);
                return w;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color ink = !Enabled ? Theme.Off : Primary ? Color.White : on ? Theme.Accent : Ink.IsEmpty ? Theme.Text : Ink, fill, edge;
            if (Primary) fill = edge = !Enabled ? Theme.Line : Down ? Color.FromArgb(23, 60, 170) : Over ? Color.FromArgb(37, 90, 230) : Theme.Accent;
            else
            {
                fill = !Enabled ? Theme.Panel : on ? Theme.AccentSoft : Down ? Theme.Press : Over ? Theme.Hover : Color.Transparent;
                edge = on ? Theme.AccentLine : Quiet && !Over ? Color.Transparent : Theme.Line;
            }
            Theme.FillRound(g, ClientRectangle, fill, edge, 5);
            int icon = Theme.Px(18), gap = Theme.Px(6), text = Text.Length == 0 ? 0 : Theme.Measure(Text, Font).Width;
            int all = (Icon == Icon.None ? 0 : icon) + (Icon == Icon.None || text == 0 ? 0 : gap) + text, x = Math.Max(Theme.Px(6), (Width - all) / 2);
            if (Icon != Icon.None)
            {
                Icons.Draw(g, Icon, new Rectangle(x, (Height - icon) / 2, icon, icon), ink);
                x += icon + gap;
            }
            if (text > 0) Theme.Write(g, Text, Font, new Rectangle(x, 0, Width - x - Theme.Px(3), Height), ink, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>A few icons of which exactly one is chosen.</summary>
    internal sealed class Segments : Flat
    {
        private readonly Icon[] icons;
        private readonly string[] tips;
        private readonly ToolTip tip;
        private int chosen, over = -1;
        public event Action<int> Picked;

        public Segments(string name, ToolTip tip, Icon[] icons, string[] tips)
        {
            Text = name;
            this.icons = icons;
            this.tips = tips;
            this.tip = tip;
            Height = Theme.Px(30);
            Cursor = Cursors.Hand;
        }

        public int Chosen
        {
            get { return chosen; }
            set
            {
                chosen = value;
                Invalidate();
            }
        }

        private Rectangle Cell(int i)
        {
            int a = Width * i / icons.Length, b = Width * (i + 1) / icons.Length;
            return new Rectangle(a, 0, b - a, Height);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int n = Math.Max(0, Math.Min(icons.Length - 1, e.X * icons.Length / Math.Max(1, Width)));
            if (n != over)
            {
                over = n;
                tip.SetToolTip(this, tips[n]);
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !ClientRectangle.Contains(e.Location) || over < 0) return;
            Chosen = over;
            if (Picked != null) Picked(over);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.FillRound(e.Graphics, ClientRectangle, Theme.Panel, Theme.Line, 5);
            for (int i = 0; i < icons.Length; i++)
            {
                Rectangle r = Cell(i), c = Rectangle.Inflate(r, -Theme.Px(2), -Theme.Px(2));
                if (i == chosen) Theme.FillRound(e.Graphics, c, Theme.AccentSoft, Theme.AccentLine, 4);
                else if (Over && i == over && Enabled) Theme.FillRound(e.Graphics, c, Theme.Hover, Color.Transparent, 4);
                int s = Theme.Px(18);
                Icons.Draw(e.Graphics, icons[i], new Rectangle(r.X + (r.Width - s) / 2, (r.Height - s) / 2, s, s), !Enabled ? Theme.Off : i == chosen ? Theme.Accent : Theme.Text);
            }
        }
    }

    /// <summary>Chooses a whole number.</summary>
    internal sealed class Slider : Flat
    {
        private readonly int low, high;
        private int value;
        private Func<int, Color> shade;

        /// <summary>While the knob is being dragged, and once when it is let go.</summary>
        public event Action<int> Sliding, Settled;

        public Slider(string name, int low, int high)
        {
            Text = name;
            this.low = low;
            this.high = high;
            Height = Theme.Px(26);
            Cursor = Cursors.Hand;
        }

        /// <summary>The colour that stands for a value; without it the bar only shows how much is chosen.</summary>
        public Func<int, Color> Shade
        {
            set
            {
                shade = value;
                Invalidate();
            }
        }

        public int Value
        {
            get { return value; }
            set
            {
                this.value = Math.Max(low, Math.Min(high, value));
                Invalidate();
            }
        }

        private int Pad { get { return Theme.Px(8); } }

        /// <summary>Where a value is on the bar.</summary>
        private float At(int v) { return Pad + (Width - 2 * Pad) * (v - low) / (float)(high - low); }

        private void Follow(int x)
        {
            int v = low + (int)Math.Round((x - Pad) * (double)(high - low) / Math.Max(1, Width - 2 * Pad));
            v = Math.Max(low, Math.Min(high, v));
            // Nothing at all in the middle of the bar is easy to hit.
            if (low < 0 && Math.Abs(x - At(0)) <= Theme.Px(3)) v = 0;
            if (v == value) return;
            Value = v;
            if (Sliding != null) Sliding(v);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Down) Follow(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Capture && e.Button == MouseButtons.Left) Follow(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && Enabled && Settled != null) Settled(value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float y = Height / 2f, x = At(value), r = Theme.Px(Over && Enabled ? 7 : 6);
            if (shade != null) PaintShades(g, y);
            else
                using (Pen p = new Pen(Theme.Line, Theme.Px(4)))
                {
                    p.StartCap = p.EndCap = LineCap.Round;
                    g.DrawLine(p, Pad, y, Width - Pad, y);
                    p.Color = Enabled ? Theme.Accent : Theme.Off;
                    if (x > Pad) g.DrawLine(p, Pad, y, x, y);
                }
            using (Brush b = new SolidBrush(Color.White)) g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
            using (Pen p = new Pen(Enabled ? Theme.Accent : Theme.Off, Theme.Px(2))) g.DrawEllipse(p, x - r, y - r, 2 * r, 2 * r);
        }

        private void PaintShades(Graphics g, float y)
        {
            const int Stops = 36;
            ColorBlend blend = new ColorBlend(Stops + 1);
            for (int i = 0; i <= Stops; i++)
            {
                blend.Positions[i] = i / (float)Stops;
                blend.Colors[i] = Enabled ? shade(low + (high - low) * i / Stops) : Theme.Line;
            }
            float h = Theme.Px(8);
            RectangleF bar = new RectangleF(Pad, y - h / 2, Width - 2 * Pad, h);
            using (GraphicsPath path = Theme.Round(bar, h / 2))
            using (LinearGradientBrush b = new LinearGradientBrush(RectangleF.Inflate(bar, 1, 1), Color.White, Color.White, LinearGradientMode.Horizontal) { InterpolationColors = blend }) g.FillPath(b, path);
            using (Pen p = new Pen(Theme.Dim, Theme.Px(1))) g.DrawLine(p, At(0), y + h / 2 + Theme.Px(1), At(0), y + h / 2 + Theme.Px(4));
        }
    }

    /// <summary>A number with small arrows. Accepts a comma as well as a point.</summary>
    internal sealed class NumberBox : Control
    {
        private readonly TextBox box = new TextBox();
        private readonly string unit;
        private readonly double low, high, step;
        private double value;
        private int over = -1;

        /// <summary>The user chose another number.</summary>
        public event Action<double> Changed;

        /// <summary>The user is done here and the focus can go back to where it was.</summary>
        public event Action Done;

        /// <param name="name">Not shown, but read out by screen readers.</param>
        public NumberBox(string name, double low, double high, double step, string unit)
        {
            Text = box.AccessibleName = name;
            this.low = low;
            this.high = high;
            this.step = step;
            this.unit = unit;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Font = Theme.Normal;
            Height = Theme.Px(30);
            box.BorderStyle = BorderStyle.None;
            box.Font = Font;
            box.BackColor = Theme.Panel;
            box.ForeColor = Theme.Text;
            box.LostFocus += delegate { Take(); };
            box.KeyDown += OnKey;
            box.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                if (box.Focused) Bump(Math.Sign(e.Delta));
            };
            Controls.Add(box);
        }

        public double Value
        {
            get { return value; }
            set
            {
                this.value = value;
                box.Text = Show(value);
            }
        }

        private string Show(double v)
        {
            string s = Math.Round(v, 2).ToString("0.##", CultureInfo.CurrentCulture);
            return s == "-0" ? "0" : s;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) Bump(e.KeyCode == Keys.Up ? 1 : -1);
            else if (e.KeyData == (Keys.Control | Keys.A)) box.SelectAll();
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape)
            {
                if (e.KeyCode == Keys.Escape) box.Text = Show(value);
                Take();
                if (Done != null) Done();
            }
            else return;
            e.Handled = e.SuppressKeyPress = true;
        }

        /// <summary>Lets the user type a number right away.</summary>
        public void Start()
        {
            box.Focus();
            box.SelectAll();
        }

        /// <summary>Uses what has been typed so far, without waiting for Enter.</summary>
        public void Take()
        {
            double v;
            string s = box.Text.Trim().Replace(',', '.');
            if (s == Show(value).Replace(',', '.')) return;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) Go(v);
            else box.Text = Show(value);
        }

        private void Go(double v)
        {
            v = Math.Max(low, Math.Min(high, v));
            bool same = Math.Abs(v - value) < 0.005;
            Value = v;
            if (!same && Changed != null) Changed(v);
        }

        private void Bump(int by)
        {
            Take();
            Go((by > 0 ? Math.Floor(value / step + 1e-6) + 1 : Math.Ceiling(value / step - 1e-6) - 1) * step);
        }

        private int Side { get { return Theme.Px(20); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int u = unit.Length == 0 ? 0 : Theme.Measure(unit, Font).Width + Theme.Px(4);
            box.SetBounds(Theme.Px(8), (Height - box.PreferredHeight) / 2 + 1, Math.Max(10, Width - Theme.Px(8) - Side - u - Theme.Px(2)), box.PreferredHeight);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int n = e.X < Width - Side ? -1 : e.Y < Height / 2 ? 0 : 1;
            if (n != over)
            {
                over = n;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            over = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (over < 0) box.Focus();
            else Bump(over == 0 ? 1 : -1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.FillRound(g, ClientRectangle, Theme.Panel, box.Focused ? Theme.Accent : Theme.Line, 5);
            for (int i = 0; i < 2; i++)
            {
                Rectangle r = new Rectangle(Width - Side - Theme.Px(1), i * Height / 2, Side, Height / 2);
                Icons.Draw(g, i == 0 ? Icon.Previous : Icon.Next, r, !Enabled ? Theme.Off : over == i ? Theme.Accent : Theme.Dim, 2.4f);
            }
            if (unit.Length > 0) Theme.Write(g, unit, Font, new Rectangle(0, 0, Width - Side - Theme.Px(4), Height), Theme.Dim, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            box.Enabled = Enabled;
            Invalidate();
            base.OnEnabledChanged(e);
        }
    }

    /// <summary>Shows a colour; a click opens a palette.</summary>
    internal sealed class Swatch : Flat
    {
        private static readonly int[] Palette =
        {
            0x000000, 0x404040, 0x7F7F7F, 0xBFBFBF, 0xE6E6E6, 0xFFFFFF, 0x8B0000, 0xC00000, 0xFF0000, 0xE8590C, 0xFFC000, 0xFFFF00,
            0x1B5E20, 0x2B8A3E, 0x92D050, 0x0B7285, 0x00B0F0, 0x0070C0, 0x002060, 0x1D4ED8, 0x3F51B5, 0x7030A0, 0xC2255C, 0x795548
        };

        private int color;
        public event Action<int> Picked;

        public Swatch()
        {
            Text = "Màu";
            Height = Theme.Px(30);
            Cursor = Cursors.Hand;
            Click += delegate { Open(); };
        }

        public int Value
        {
            get { return color; }
            set
            {
                color = value;
                Invalidate();
            }
        }

        private void Open()
        {
            PopupPanel popup = new PopupPanel();
            int cell = Theme.Px(26), pad = Theme.Px(8);
            Palette p = new Palette(Palette, color, cell) { Location = new Point(pad, pad) };
            FlatButton more = new FlatButton(Icon.None, "Màu khác…", delegate
            {
                popup.Close();
                using (ColorDialog d = new ColorDialog { FullOpen = true, Color = Theme.FromRgb(color) })
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) Pick(Theme.ToRgb(d.Color));
            }) { Quiet = true };
            more.SetBounds(pad, p.Bottom + Theme.Px(6), p.Width, Theme.Px(28));
            p.Picked += delegate(int c)
            {
                popup.Close();
                Pick(c);
            };
            popup.Content.Controls.Add(p);
            popup.Content.Controls.Add(more);
            popup.Content.Size = new Size(p.Width + 2 * pad, more.Bottom + pad);
            popup.Open(this);
        }

        private void Pick(int c)
        {
            Value = c;
            if (Picked != null) Picked(c);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.FillRound(e.Graphics, ClientRectangle, Over && Enabled ? Theme.Hover : Theme.Panel, Theme.Line, 5);
            int s = Theme.Px(16);
            Rectangle r = new Rectangle(Theme.Px(7), (Height - s) / 2, Width - Theme.Px(7) - Theme.Px(20), s);
            Theme.FillRound(e.Graphics, r, Enabled ? Theme.FromRgb(color) : Theme.Line, Color.FromArgb(60, 0, 0, 0), 3);
            Icons.Draw(e.Graphics, Icon.Down, new Rectangle(Width - Theme.Px(19), (Height - s) / 2, s, s), Enabled ? Theme.Dim : Theme.Off, 2f);
        }
    }

    internal sealed class Palette : Flat
    {
        private const int Across = 6;
        private readonly int[] colors;
        private readonly int current, cell;
        private int over = -1;
        public event Action<int> Picked;

        public Palette(int[] colors, int current, int cell)
        {
            Text = "Bảng màu";
            this.colors = colors;
            this.current = current;
            this.cell = cell;
            Size = new Size(Across * cell, (colors.Length + Across - 1) / Across * cell);
            Cursor = Cursors.Hand;
        }

        private int At(Point p)
        {
            int x = p.X / cell, i = p.Y / cell * Across + x;
            return p.X < 0 || p.Y < 0 || x >= Across || i >= colors.Length ? -1 : i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            over = At(e.Location);
            Invalidate();
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int i = At(e.Location);
            if (i >= 0 && Picked != null) Picked(colors[i]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            for (int i = 0; i < colors.Length; i++)
            {
                Rectangle r = new Rectangle(i % Across * cell, i / Across * cell, cell, cell);
                if (colors[i] == current || i == over) Theme.FillRound(e.Graphics, r, Color.Transparent, colors[i] == current ? Theme.Accent : Theme.Dim, 4);
                Theme.FillRound(e.Graphics, Rectangle.Inflate(r, -Theme.Px(3), -Theme.Px(3)), Theme.FromRgb(colors[i]), Color.FromArgb(60, 0, 0, 0), 3);
            }
        }
    }

    /// <summary>A small window under a control that closes as soon as the user clicks elsewhere.</summary>
    internal sealed class PopupPanel : ToolStripDropDown
    {
        public readonly Control Content = new Panel { BackColor = Theme.Panel };

        /// <summary>
        /// The one that was open before. It is thrown away only now, because messages for it can still be under
        /// way right after it was closed.
        /// </summary>
        private static PopupPanel last;

        public PopupPanel()
        {
            AutoSize = false;
            Padding = Margin = Padding.Empty;
            BackColor = Theme.Panel;
        }

        public void Open(Control under) { Open(under, new Point(0, under.Height + Theme.Px(2))); }

        public void Open(Control of, Point at)
        {
            ToolStripControlHost host = new ToolStripControlHost(Content) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, Size = Content.Size };
            Items.Add(host);
            Size = new Size(Content.Width + 2, Content.Height + 2);
            if (last != null) last.Dispose();
            last = this;
            Show(of, at);
        }
    }

    internal sealed class BarItem
    {
        public Icon Icon;
        public string Text = "", Tip = "";
        public Action Click;
        public bool Enabled = true, On, Visible = true;

        /// <summary>The words are dropped only when the window is really narrow.</summary>
        public bool Important;

        /// <summary>A line in front of it.</summary>
        public bool Gap;

        /// <summary>Shows text only, at least this wide.</summary>
        public int Label;
        internal Rectangle Bounds;
    }

    /// <summary>The row of buttons at the top. When it gets narrow, buttons lose their words before they lose anything else.</summary>
    internal sealed class Bar : Flat
    {
        public readonly List<BarItem> Front = new List<BarItem>(), Back = new List<BarItem>();
        private readonly ToolTip tip;
        private BarItem over, pressed;
        private int level;

        public Bar(ToolTip tip)
        {
            this.tip = tip;
            Text = "Thanh công cụ";
            Height = Theme.Px(46);
            Dock = DockStyle.Top;
        }

        private bool Words(BarItem i) { return i.Text.Length > 0 && (level == 0 || (level == 1 && i.Important)); }

        private int WidthOf(BarItem i)
        {
            if (!i.Visible) return 0;
            int gap = i.Gap ? Theme.Px(13) : 0;
            if (i.Label > 0) return gap + Math.Max(Theme.Px(i.Label), Theme.Measure(i.Text, Font).Width + Theme.Px(10));
            return gap + Theme.Px(34) + (Words(i) ? Theme.Measure(i.Text, Font).Width + Theme.Px(6) : 0);
        }

        private int Total()
        {
            int w = Theme.Px(16);
            foreach (BarItem i in Front) w += WidthOf(i);
            foreach (BarItem i in Back) w += WidthOf(i);
            return w;
        }

        /// <summary>Call after changing any item.</summary>
        public void Arrange()
        {
            for (level = 0; level < 2 && Total() > Width; level++) { }
            int h = Theme.Px(34), y = (Height - h) / 2, x = Theme.Px(8);
            foreach (BarItem i in Front) x = Put(i, x, y, h);
            x = Width - Theme.Px(8);
            foreach (BarItem i in Back) x -= WidthOf(i);
            foreach (BarItem i in Back) x = Put(i, x, y, h);
            Invalidate();
        }

        private int Put(BarItem i, int x, int y, int h)
        {
            int w = WidthOf(i), gap = i.Gap ? Theme.Px(13) : 0;
            i.Bounds = i.Visible ? new Rectangle(x + gap, y, w - gap, h) : Rectangle.Empty;
            return x + w;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Arrange();
        }

        private BarItem At(Point p)
        {
            foreach (List<BarItem> list in new[] { Front, Back })
                foreach (BarItem i in list)
                    if (i.Click != null && i.Bounds.Contains(p)) return i;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            BarItem i = At(e.Location);
            if (i != over)
            {
                over = i;
                tip.SetToolTip(this, i == null ? "" : i.Tip);
                Cursor = i != null && i.Enabled ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            over = null;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            pressed = e.Button == MouseButtons.Left ? At(e.Location) : null;
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            BarItem i = pressed;
            pressed = null;
            base.OnMouseUp(e);
            if (i != null && i.Enabled && At(e.Location) == i) i.Click();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            foreach (List<BarItem> list in new[] { Front, Back })
                foreach (BarItem i in list) if (i.Visible) PaintItem(g, i);
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }

        private void PaintItem(Graphics g, BarItem i)
        {
            Rectangle r = i.Bounds;
            if (i.Gap)
                using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, r.X - Theme.Px(7), Theme.Px(11), r.X - Theme.Px(7), Height - Theme.Px(12));
            if (i.On) Theme.FillRound(g, r, Theme.AccentSoft, Theme.AccentLine, 5);
            else if (i == over && i.Enabled) Theme.FillRound(g, r, i == pressed ? Theme.Press : Theme.Hover, Color.Transparent, 5);
            Color ink = !i.Enabled ? Theme.Off : i.On ? Theme.Accent : Theme.Text;
            if (i.Label > 0)
            {
                Theme.Write(g, i.Text, Font, r, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                return;
            }
            int s = Theme.Px(20);
            Icons.Draw(g, i.Icon, new Rectangle(r.X + Theme.Px(7), r.Y + (r.Height - s) / 2, s, s), ink);
            if (Words(i)) Theme.Write(g, i.Text, Font, new Rectangle(r.X + Theme.Px(32), r.Y, r.Width - Theme.Px(32), r.Height), ink, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    internal enum Mood
    {
        Info,
        Warn,
        Bad
    }

    /// <summary>A message below the page, with up to two things the user can do about it.</summary>
    internal sealed class Notice : Flat
    {
        private readonly Timer timer = new Timer();
        private readonly FlatButton close, first, second;
        private Action onFirst, onSecond;
        private Mood mood;

        public Notice()
        {
            // At the bottom, so that the page does not move under the mouse when something is said.
            Dock = DockStyle.Bottom;
            // The window asks for the height while it hands out the places. Changing the height afterwards would
            // leave the notice below the edge of the window, because Windows Forms does not start over for that.
            AutoSize = true;
            Visible = false;
            close = new FlatButton(Icon.Cross, "", delegate { Clear(); }) { Quiet = true };
            first = new FlatButton(Icon.None, "", delegate { Run(onFirst); });
            second = new FlatButton(Icon.None, "", delegate { Run(onSecond); });
            Controls.AddRange(new Control[] { close, first, second });
            timer.Tick += delegate { Clear(); };
        }

        private void Run(Action a)
        {
            Clear();
            if (a != null) a();
        }

        public void Clear()
        {
            timer.Stop();
            if (Visible) Visible = false;
        }

        public void Tell(Mood mood, string text) { Tell(mood, text, null, null, null, null); }

        public void Tell(Mood mood, string text, string button, Action action, string button2, Action action2)
        {
            timer.Stop();
            this.mood = mood;
            Text = text;
            onFirst = action;
            onSecond = action2;
            first.Visible = action != null;
            first.Text = button ?? "";
            second.Visible = action2 != null;
            second.Text = button2 ?? "";
            BackColor = mood == Mood.Info ? Theme.AccentSoft : mood == Mood.Warn ? Theme.WarnSoft : Theme.BadSoft;
            foreach (Control c in Controls) c.BackColor = BackColor;
            if (Visible) Parent.PerformLayout(this, "Text");
            else Visible = true;
            Arrange();
            Invalidate();
            if (mood == Mood.Bad || action != null) return;
            timer.Interval = 5000 + 60 * text.Length;
            timer.Start();
        }

        private int TextRight { get { return second.Visible ? second.Left : first.Visible ? first.Left : close.Left; } }

        private void Arrange()
        {
            int h = Theme.Px(26), x = Width - Theme.Px(6) - h;
            close.SetBounds(x, Theme.Px(5), h, h);
            foreach (FlatButton b in new[] { first, second })
            {
                if (!b.Visible) continue;
                x -= b.Fit + Theme.Px(6);
                b.SetBounds(x, Theme.Px(5), b.Fit, h);
            }
        }

        public override Size GetPreferredSize(Size room)
        {
            int text = room.Width - Theme.Px(6 + 26 + 48);
            if (onFirst != null) text -= first.Fit + Theme.Px(6);
            if (onSecond != null) text -= second.Fit + Theme.Px(6);
            return new Size(room.Width, Math.Max(Theme.Px(36), Theme.MeasureHeight(Text, Font, Math.Max(60, text)) + Theme.Px(14)));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color ink = mood == Mood.Info ? Theme.Accent : mood == Mood.Warn ? Theme.Warn : Theme.Bad;
            int s = Theme.Px(20), left = Theme.Px(42), high = Theme.MeasureHeight(Text, Font, Math.Max(60, TextRight - left - Theme.Px(6)));
            Icons.Draw(e.Graphics, mood == Mood.Info ? Icon.Info : Icon.Warning, new Rectangle(Theme.Px(13), Theme.Px(8), s, s), ink);
            Theme.Write(e.Graphics, Text, Font, new Rectangle(left, (Height - high) / 2, TextRight - left - Theme.Px(6), high), Theme.Text, TextFormatFlags.WordBreak);
            using (Pen p = new Pen(Color.FromArgb(40, 0, 0, 0))) e.Graphics.DrawLine(p, 0, 0, Width, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
