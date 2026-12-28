using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;
using SuaPdf.Core;

namespace SuaPdf.UI
{
    /// <summary>One entry of the font list.</summary>
    internal sealed class FontChoice
    {
        public string Name;

        /// <summary>Said behind the name in a quieter colour.</summary>
        public string Note = "";

        /// <summary>A font of the document, or else the name of an installed family.</summary>
        public DocFont Own;
        public string Family;
        public override string ToString() { return Name; }
    }

    /// <summary>
    /// The list of fonts. Typing finds a name by its first letters; Windows does that only for lists in alphabetical order
    /// and goes by single letters here. The font never changes by accident, like when the wheel passes over the closed list.
    /// </summary>
    internal sealed class FontList : ComboBox
    {
        private string typed = "";
        private int last, before;

        protected override void OnDropDown(EventArgs e)
        {
            typed = "";
            before = SelectedIndex;
            base.OnDropDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && DroppedDown) SelectedIndex = before;
            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (e.Handled || e.KeyChar < ' ' && e.KeyChar != '\b') return;
            e.Handled = true;
            if (!DroppedDown) return;
            if (unchecked(Environment.TickCount - last) > 1200) typed = "";
            last = Environment.TickCount;
            if (e.KeyChar != '\b') typed += e.KeyChar;
            else if (typed.Length > 0) typed = typed.Remove(typed.Length - 1);
            List<string> names = new List<string>();
            foreach (object o in Items) names.Add(o.ToString());
            int found = Find(names, typed, SelectedIndex);
            if (found >= 0) SelectedIndex = found;
        }

        /// <summary>The name that fits best to what has been typed, or -1.</summary>
        public static int Find(List<string> names, string typed, int current)
        {
            string want = Letters(typed);
            if (want.Length == 0) return -1;
            List<string> all = names.ConvertAll<string>(Letters);
            int n = all.IndexOf(want);
            if (n < 0) n = all.FindIndex(delegate(string x) { return x.StartsWith(want, StringComparison.Ordinal); });
            // The same letter again and again goes through the names that begin with it.
            for (int i = 1; n < 0 && want.Trim(want[0]).Length == 0 && i <= all.Count; i++)
                if (all[(current + i) % all.Count].StartsWith(want.Substring(0, 1), StringComparison.Ordinal)) n = (current + i) % all.Count;
            if (n < 0) n = all.FindIndex(delegate(string x) { return x.Contains(want); });
            if (n >= 0 || Encoding.UTF8.GetByteCount(typed) == typed.Length) return n;
            // A Vietnamese keyboard program makes "Ảial" or "Ẩil" of Arial: the same keys in another order.
            foreach (string w in new[] { want, want.Replace("uw", "w") })
            {
                string keys = InOrder(w);
                n = all.FindIndex(delegate(string x) { return InOrder(x) == keys; });
                if (n < 0) n = all.FindIndex(delegate(string x) { return x.Length > keys.Length && InOrder(x.Substring(0, keys.Length)) == keys; });
                if (n >= 0) break;
            }
            return n;
        }

        /// <summary>Small letters and digits only, accents as the keys that make them in Telex.</summary>
        private static string Letters(string s)
        {
            StringBuilder b = new StringBuilder();
            char letter = ' ';
            foreach (char c in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            {
                int mark = "\u0301\u0300\u0309\u0303\u0323\u0306\u031B".IndexOf(c);
                if (mark >= 0) b.Append("sfrxjww"[mark]);
                else if (c == '\u0302') b.Append(letter);
                else if (c == 'đ') b.Append("dd");
                else if (char.IsLetterOrDigit(c)) b.Append(letter = c);
            }
            return b.ToString();
        }

        private static string InOrder(string s)
        {
            char[] c = s.ToCharArray();
            Array.Sort(c);
            return new string(c);
        }
    }

    /// <summary>A box to tick.</summary>
    internal sealed class Tick : Flat
    {
        private bool on;

        public Tick(string text, Action<bool> changed)
        {
            Text = text;
            Height = Theme.Px(24);
            Cursor = Cursors.Hand;
            Click += delegate
            {
                On = !On;
                changed(On);
            };
        }

        public bool On
        {
            get { return on; }
            set
            {
                on = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int s = Theme.Px(16);
            Rectangle r = new Rectangle(0, (Height - s) / 2, s, s);
            Theme.FillRound(e.Graphics, r, !on ? Theme.Panel : Enabled ? Theme.Accent : Theme.Off, on ? Color.Transparent : Over ? Theme.Accent : Theme.Off, 3);
            if (on) Icons.Draw(e.Graphics, Icon.Check, r, Color.White, 3f);
            Theme.Write(e.Graphics, Text, Font, new Rectangle(s + Theme.Px(7), 0, Width - s - Theme.Px(7), Height), Enabled ? Theme.Text : Theme.Off, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>What lies at the place that was clicked, from the top down.</summary>
    internal sealed class LayerList : Flat
    {
        private List<Layer> layers = new List<Layer>();
        private Layer current;
        private int over = -1;
        public event Action<Layer> Picked;

        private int Row { get { return Theme.Px(30); } }
        public int Need { get { return layers.Count * Row; } }

        public LayerList()
        {
            Text = "Các lớp";
            Cursor = Cursors.Hand;
        }

        public void Fill(List<Layer> list, Layer chosen)
        {
            layers = list;
            current = chosen;
            over = -1;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int n = e.Y / Row;
            if (n >= layers.Count) n = -1;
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
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int n = e.Y / Row;
            if (e.Button == MouseButtons.Left && n >= 0 && n < layers.Count && Picked != null) Picked(layers[n]);
        }

        public static Icon IconOf(Layer l)
        {
            if (l.Line != null) return Icon.Letter;
            switch (l.Shape.Kind)
            {
                case ShapeKind.Image: return Icon.Picture;
                case ShapeKind.Form: return Icon.Group;
                case ShapeKind.Annotation: return Icon.Stamp;
            }
            return Icon.Box;
        }

        public static string NameOf(Layer l)
        {
            if (l.Line != null) return l.Line.Text.Trim();
            ShapeItem s = l.Shape;
            switch (s.Kind)
            {
                case ShapeKind.Image: return "Ảnh " + s.PixelWidth + " × " + s.PixelHeight;
                case ShapeKind.Form: return "Nhóm hình và chữ";
                case ShapeKind.Shading: return "Mảng chuyển màu";
                case ShapeKind.Annotation: return Annotation(s.Content == null ? "" : s.Content.AnnotSubtype);
            }
            if (s.Bounds.Width < 2 || s.Bounds.Height < 2) return "Đường kẻ";
            return s.Fill ? "Hình tô màu" : "Hình có viền";
        }

        private static string Annotation(string subtype)
        {
            switch (subtype)
            {
                case "Widget": return "Ô biểu mẫu";
                case "Highlight": return "Tô sáng";
                case "Stamp": return "Con dấu";
                case "FreeText": return "Khung chữ";
                case "Ink": return "Nét vẽ tay";
                case "Text": return "Ghi chú";
                case "Link": return "Liên kết";
            }
            return "Chú thích";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            for (int i = 0; i < layers.Count; i++)
            {
                Layer l = layers[i];
                Rectangle r = new Rectangle(0, i * Row, Width, Row - Theme.Px(2));
                bool on = l.Is(current);
                if (on || i == over) Theme.FillRound(g, r, on ? Theme.AccentSoft : Theme.Hover, on ? Theme.AccentLine : Color.Transparent, 4);
                int s = Theme.Px(17);
                Rectangle icon = new Rectangle(r.X + Theme.Px(7), r.Y + (r.Height - s) / 2, s, s);
                Icons.Draw(g, IconOf(l), icon, on ? Theme.Accent : Theme.Dim);
                string note = l.Line == null ? "" : l.Line.Invisible ? "chữ ẩn" : l.Covered ? "bị che" : "";
                int right = r.Right - Theme.Px(6);
                if (note.Length > 0)
                {
                    int w = Theme.Measure(note, Theme.Small).Width + Theme.Px(4);
                    Theme.Write(g, note, Theme.Small, new Rectangle(right - w, r.Y, w, r.Height), l.Covered && !l.Line.Invisible ? Theme.Under : Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
                    right -= w + Theme.Px(4);
                }
                if (l.Shape != null && l.Shape.Fill && l.Shape.Kind == ShapeKind.Path)
                {
                    int c = Theme.Px(12);
                    Theme.FillRound(g, new Rectangle(right - c, r.Y + (r.Height - c) / 2, c, c), Theme.FromRgb(l.Shape.State.Fill.Argb), Color.FromArgb(70, 0, 0, 0), 2);
                    right -= c + Theme.Px(6);
                }
                Theme.Write(g, NameOf(l), Font, new Rectangle(icon.Right + Theme.Px(8), r.Y, right - icon.Right - Theme.Px(8), r.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>Properties of what is selected, and the layers at that place. Shows and reports; the window decides.</summary>
    internal sealed class SidePanel : Panel
    {
        private readonly ToolTip tip;
        private readonly Label title, about, fontNote, keepLabel, alphaLabel, alphaValue, angleLabel, hueLabel, hueNote, layersLabel, help;
        private readonly List<Control> rows = new List<Control>();

        public readonly FontList FontBox;
        public readonly FlatButton BoldButton, ItalicButton, Respace, Front, Brush, Remove, Everywhere, Extra, NewPicture;
        public readonly NumberBox SizeBox, AngleBox, HueBox;
        public readonly Swatch Ink;
        public readonly Segments Keep;
        public readonly Tick FitWidth;
        public readonly Slider Alpha, Hue;
        public readonly LayerList Layers;

        public event Action<string> Pressed;
        public event Action<FontChoice> FontPicked;
        public event Action<bool> FitChanged;
        private bool filling;
        private int used;

        public SidePanel(ToolTip tip)
        {
            this.tip = tip;
            BackColor = Theme.Panel;
            Font = Theme.Normal;
            Width = Theme.Px(292);
            Dock = DockStyle.Right;
            AutoScroll = true;
            DoubleBuffered = true;

            title = Say(Theme.Bold, Theme.Text);
            about = Say(Theme.Small, Theme.Dim);
            FontBox = new FontList { DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed, FlatStyle = FlatStyle.System, Font = Theme.Normal, MaxDropDownItems = 18, ItemHeight = Theme.Px(20), TabStop = false, AccessibleName = "Font" };
            FontBox.DrawItem += DrawFont;
            FontBox.SelectionChangeCommitted += delegate { FontChosen(); };
            FontBox.DropDownClosed += delegate { FontChosen(); };
            FontBox.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                HandledMouseEventArgs h = e as HandledMouseEventArgs;
                if (h == null || FontBox.DroppedDown) return;
                h.Handled = true;
                OnMouseWheel(new MouseEventArgs(e.Button, e.Clicks, e.X, e.Y, e.Delta));
            };
            Controls.Add(FontBox);
            fontNote = Say(Theme.Small, Theme.Dim);
            BoldButton = Button(Icon.None, "B", "Đậm (Ctrl+B)", "bold");
            BoldButton.Font = Theme.Bold;
            ItalicButton = Button(Icon.None, "I", "Nghiêng (Ctrl+I)", "italic");
            ItalicButton.Font = new Font("Times New Roman", 10.5f, FontStyle.Italic | FontStyle.Bold);
            SizeBox = new NumberBox("Cỡ chữ", 0.5, 2000, 0.5, "pt");
            tip.SetToolTip(SizeBox, "Cỡ chữ");
            Ink = new Swatch();
            tip.SetToolTip(Ink, "Màu");
            keepLabel = Say(Theme.Small, Theme.Dim);
            keepLabel.Text = "Khi chữ dài hoặc ngắn đi, giữ nguyên:";
            Keep = new Segments("Giữ nguyên", tip, new[] { Icon.KeepAuto, Icon.KeepStart, Icon.KeepCenter, Icon.KeepEnd, Icon.KeepBoth },
                new[] { "Tự nhận biết theo các dòng xung quanh", "Mép trái", "Chính giữa", "Mép phải", "Cả hai mép (căn đều)" });
            FitWidth = new Tick("Co chữ cho vừa chỗ cũ", delegate(bool on) { if (FitChanged != null) FitChanged(on); });
            tip.SetToolTip(FitWidth, "Chữ mới dài hơn thì được ép hẹp lại để không lấn sang bên cạnh");
            alphaLabel = Say(Theme.Small, Theme.Dim);
            alphaLabel.Text = "Độ đậm";
            alphaValue = Say(Theme.Small, Theme.Dim);
            alphaValue.TextAlign = ContentAlignment.MiddleRight;
            Alpha = new Slider("Độ đậm", 0, 100) { Value = 100 };
            Alpha.Sliding += delegate(int v) { alphaValue.Text = v + "%"; };
            angleLabel = Say(Theme.Small, Theme.Dim);
            angleLabel.Text = "Góc xoay";
            AngleBox = new NumberBox("Góc xoay", -360, 360, 1, "°");
            hueLabel = Say(Theme.Small, Theme.Dim);
            hueLabel.Text = "Góc màu (0° là màu gốc)";
            hueNote = Say(Theme.Small, Theme.Dim);
            Hue = new Slider("Thanh góc màu", -180, 180);
            tip.SetToolTip(Hue, "Xoay mọi màu của ảnh quanh vòng màu. Dải màu cho biết màu chính của ảnh sẽ thành màu gì.");
            HueBox = new NumberBox("Góc màu", -360, 360, 5, "°");
            NewPicture = Button(Icon.Picture, "Thay ảnh…", "Đặt ảnh khác vào đúng chỗ của ảnh này", "picture");
            Respace = Button(Icon.Space, "Dàn lại chữ", "Trả khoảng cách giữa các chữ về tự nhiên, cho dòng bị phần mềm khác làm xô lệch", "respace");
            Front = Button(Icon.Front, "Đưa lên trên", "Đưa ra khỏi lớp phủ, lên trên mọi thứ khác", "front");
            Brush = Button(Icon.Brush, "Chép định dạng", "Lấy font, cỡ, màu và lề của dòng này áp cho các dòng khác", "brush");
            Remove = Button(Icon.Delete, "Xoá", "Xoá (Delete)", "delete");
            Remove.Ink = Theme.Bad;
            Everywhere = Button(Icon.Pages, "Làm y hệt ở mọi trang", "Lặp lại thay đổi vừa rồi ở mọi trang có cùng nội dung này", "everywhere");
            Extra = Button(Icon.None, "", "", "extra");
            layersLabel = Say(Theme.Small, Theme.Dim);
            layersLabel.Text = "Các lớp tại chỗ bấm, trên cùng xếp trước";
            Layers = new LayerList();
            Controls.Add(Layers);
            help = Say(Theme.Normal, Theme.Dim);
            foreach (Control c in new Control[] { SizeBox, Ink, Keep, FitWidth, Alpha, AngleBox, Hue, HueBox }) Controls.Add(c);
        }

        private Label Say(Font font, Color color)
        {
            Label l = new Label { Font = font, ForeColor = color, AutoSize = false, UseMnemonic = false, BackColor = Color.Transparent };
            Controls.Add(l);
            return l;
        }

        private FlatButton Button(Icon icon, string text, string hint, string command)
        {
            FlatButton b = new FlatButton(icon, text, delegate { if (Pressed != null) Pressed(command); });
            tip.SetToolTip(b, hint);
            Controls.Add(b);
            return b;
        }

        private void DrawFont(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            FontChoice c = (FontChoice)FontBox.Items[e.Index];
            bool on = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (Brush b = new SolidBrush(on ? Theme.AccentSoft : Theme.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle r = Rectangle.Inflate(e.Bounds, -Theme.Px(3), 0);
            int w = c.Note.Length == 0 ? 0 : Theme.Measure(c.Note, Theme.Small).Width + Theme.Px(4);
            Theme.Write(e.Graphics, c.Name, Theme.Normal, new Rectangle(r.X, r.Y, r.Width - w, r.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (w > 0) Theme.Write(e.Graphics, c.Note, Theme.Small, r, Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }

        /// <summary>Fills the font list; the first entry is the one in use.</summary>
        public void SetFonts(List<FontChoice> list, string note)
        {
            filling = true;
            FontBox.BeginUpdate();
            FontBox.Items.Clear();
            FontBox.Items.AddRange(list.ToArray());
            FontBox.EndUpdate();
            FontBox.SelectedIndex = used = list.Count > 0 ? 0 : -1;
            filling = false;
            if (fontNote.Text == note) return;
            fontNote.Text = note;
            Arrange();
        }

        private void FontChosen()
        {
            if (filling || FontBox.SelectedIndex < 0 || FontBox.SelectedIndex == used) return;
            used = FontBox.SelectedIndex;
            if (FontPicked != null) FontPicked((FontChoice)FontBox.SelectedItem);
        }

        public void SetAlpha(double a)
        {
            Alpha.Value = (int)Math.Round(a * 100);
            alphaValue.Text = Alpha.Value + "%";
        }

        public void SetHue(double angle)
        {
            Hue.Value = (int)Math.Round(angle > 180 ? angle - 360 : angle < -180 ? angle + 360 : angle);
            HueBox.Value = angle;
        }

        /// <summary>Why the colours cannot be turned.</summary>
        public string HueNote { set { hueNote.Text = value; } }

        /// <summary>The words below the heading, while something is being dragged.</summary>
        public string Details
        {
            set
            {
                bool same = Theme.MeasureHeight(value, about.Font, about.Width) + Theme.Px(2) == about.Height;
                about.Text = value;
                if (!same) Arrange();
            }
        }

        [Flags]
        public enum Parts
        {
            Nothing = 0,
            Font = 1,
            Color = 2,
            Alpha = 4,
            Angle = 8,
            Keep = 16,
            LineTools = 32,
            Front = 64,
            Remove = 128,
            Everywhere = 256,
            Layers = 512,
            Help = 1024,
            Extra = 2048,
            Picture = 4096,
            Hue = 8192
        }

        private Parts parts;

        /// <summary>Chooses what to show.</summary>
        public void Show(string heading, string details, Parts parts)
        {
            title.Text = heading;
            about.Text = details ?? "";
            this.parts = parts;
            Arrange();
        }

        public string Help { set { help.Text = value; } }

        private bool Has(Parts p) { return (parts & p) != 0; }

        private void Arrange()
        {
            SuspendLayout();
            int x = Theme.Px(14), w = ClientSize.Width - 2 * x, y = Theme.Px(12) + AutoScrollPosition.Y, gap = Theme.Px(8), h = Theme.Px(30);
            rows.Clear();
            Put(title, x, y, w, Theme.Px(20));
            y += Theme.Px(21);
            y = PutText(about, x, y, w, true) + Theme.Px(8);
            if (Has(Parts.Picture))
            {
                Put(NewPicture, x, y, w, h);
                y += h + gap;
            }
            if (Has(Parts.Hue))
            {
                Put(hueLabel, x, y + Theme.Px(8), w - Theme.Px(100), Theme.Px(18));
                Put(HueBox, x + w - Theme.Px(94), y, Theme.Px(94), h);
                y += h + Theme.Px(2);
                Put(Hue, x - Theme.Px(6), y, w + Theme.Px(12), Theme.Px(26));
                y = PutText(hueNote, x, y + Theme.Px(26), w, true) + gap;
            }
            bool font = Has(Parts.Font);
            if (font)
            {
                Put(FontBox, x, y, w, FontBox.Height);
                y += FontBox.Height + Theme.Px(3);
                y = PutText(fontNote, x, y, w, true) + Theme.Px(6);
            }
            if (font || Has(Parts.Color))
            {
                int cx = x;
                if (font)
                {
                    Put(BoldButton, cx, y, h, h);
                    Put(ItalicButton, cx + h + Theme.Px(4), y, h, h);
                    cx += 2 * h + Theme.Px(12);
                    Put(SizeBox, cx, y, Theme.Px(94), h);
                    cx += Theme.Px(102);
                }
                if (Has(Parts.Color)) Put(Ink, cx, y, font ? x + w - cx : Theme.Px(94), h);
                y += h + gap;
            }
            if (Has(Parts.Keep))
            {
                y = PutText(keepLabel, x, y, w, true) + Theme.Px(3);
                Put(Keep, x, y, w, h);
                y += h + Theme.Px(6);
                Put(FitWidth, x, y, w, Theme.Px(24));
                y += Theme.Px(24) + gap;
            }
            if (Has(Parts.Alpha))
            {
                Put(alphaLabel, x, y + Theme.Px(5), Theme.Px(56), Theme.Px(18));
                Put(Alpha, x + Theme.Px(56), y, w - Theme.Px(56) - Theme.Px(40), Theme.Px(26));
                Put(alphaValue, x + w - Theme.Px(40), y + Theme.Px(5), Theme.Px(40), Theme.Px(18));
                y += Theme.Px(26) + gap;
            }
            if (Has(Parts.Angle))
            {
                Put(angleLabel, x, y + Theme.Px(8), Theme.Px(60), Theme.Px(18));
                Put(AngleBox, x + Theme.Px(64), y, Theme.Px(94), h);
                y += h + gap;
            }
            if (Has(Parts.Extra))
            {
                Put(Extra, x, y, w, h);
                y += h + gap;
            }
            List<FlatButton> grid = new List<FlatButton>();
            if (Has(Parts.LineTools)) grid.AddRange(new[] { Brush, Respace });
            if (Has(Parts.Front)) grid.Add(Front);
            if (Has(Parts.Remove)) grid.Add(Remove);
            for (int i = 0; i < grid.Count; i++)
            {
                int half = (w - Theme.Px(6)) / 2;
                Put(grid[i], i % 2 == 0 ? x : x + w - half, y, half, h);
                if (i % 2 == 1 || i == grid.Count - 1) y += h + Theme.Px(6);
            }
            if (Has(Parts.Everywhere))
            {
                Put(Everywhere, x, y, w, h);
                y += h + Theme.Px(6);
            }
            if (Has(Parts.Layers))
            {
                y += Theme.Px(8);
                y = PutText(layersLabel, x, y, w, true) + Theme.Px(4);
                Put(Layers, x - Theme.Px(4), y, w + Theme.Px(8), Math.Max(1, Layers.Need));
                y += Layers.Need + gap;
            }
            if (Has(Parts.Help)) y = PutText(help, x, y, w, true) + gap;
            // Visible is false for everything until the window is shown, so it cannot tell what still needs hiding.
            foreach (Control c in Controls)
                if (!rows.Contains(c)) c.Visible = false;
            AutoScrollMinSize = new Size(0, y - AutoScrollPosition.Y + Theme.Px(6));
            ResumeLayout();
        }

        private void Put(Control c, int x, int y, int w, int h)
        {
            c.SetBounds(x, y, w, h);
            if (!c.Visible) c.Visible = true;
            rows.Add(c);
        }

        private int PutText(Label l, int x, int y, int w, bool wrap)
        {
            if (l.Text.Length == 0) return y;
            int h = Theme.MeasureHeight(l.Text, l.Font, w) + Theme.Px(2);
            Put(l, x, y, w, h);
            return y + h;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (title != null) Arrange();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Theme.Line)) e.Graphics.DrawLine(p, 0, 0, 0, Height);
        }
    }
}
