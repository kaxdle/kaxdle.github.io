using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>
    /// The small editor that floats next to the text being changed. It always shows plain horizontal text in a
    /// comfortable size, whatever the angle, size or colour of the text on the page.
    /// </summary>
    internal sealed class LineBox : Control
    {
        /// <summary>A text box that hands over the keys which mean something to the window.</summary>
        private sealed class Input : TextBox
        {
            public Func<Keys, bool> Special;

            protected override bool IsInputKey(Keys k) { return (k & Keys.KeyCode) == Keys.Tab || base.IsInputKey(k); }

            protected override bool ProcessCmdKey(ref Message m, Keys k) { return Special(k) || base.ProcessCmdKey(ref m, k); }
        }

        private struct Moment
        {
            public string Text;
            public int Caret;
            public DateTime When;
        }

        private readonly Input box = new Input();
        private readonly FlatButton ok, cancel;
        private readonly List<Moment> past = new List<Moment>(), future = new List<Moment>();
        private Moment now;
        private bool quiet, many;
        private string hint = "";
        private Color hintColor = Theme.Dim;

        public event Action TextEdited, Accepted, Cancelled;

        /// <summary>Go on to the next line (1) or back to the one before (-1).</summary>
        public event Action<int> Step;
        public event Action<int, Point> Wheel;

        public LineBox(ToolTip tip)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Visible = false;
            box.BorderStyle = BorderStyle.None;
            box.Font = new Font("Segoe UI", 11.25f);
            box.ForeColor = Theme.Text;
            box.BackColor = Theme.Panel;
            box.HideSelection = false;
            box.Special = OnKey;
            box.TextChanged += delegate { if (!quiet) Changed(); };
            box.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                if (Wheel != null) Wheel(e.Delta, new Point(Left + box.Left + e.X, Top + box.Top + e.Y));
            };
            ok = new FlatButton(Icon.Check, "", delegate { Raise(Accepted); }) { Quiet = true, Ink = Theme.Accent };
            cancel = new FlatButton(Icon.Cross, "", delegate { Raise(Cancelled); }) { Quiet = true, Ink = Theme.Dim };
            tip.SetToolTip(ok, "Xong (Enter)");
            tip.SetToolTip(cancel, "Bỏ thay đổi (Esc)");
            Controls.AddRange(new Control[] { box, ok, cancel });
        }

        private static void Raise(Action a)
        {
            if (a != null) a();
        }

        public string Value { get { return box.Text; } }
        public bool Typing { get { return Visible && box.Focused; } }

        /// <param name="several">Several lines: Enter starts a new one and Ctrl+Enter finishes.</param>
        public void Open(string text, int from, int length, bool several)
        {
            quiet = true;
            many = several;
            box.Multiline = several;
            box.AcceptsReturn = several;
            box.WordWrap = false;
            box.Text = text;
            quiet = false;
            past.Clear();
            future.Clear();
            now = new Moment { Text = text, Caret = from };
            Visible = true;
            BringToFront();
            Focus();
            box.Select(Math.Min(from, text.Length), length);
            Tell(null, false);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            box.Focus();
        }

        /// <summary>Continues with the text as it is now, for instance after the font was changed.</summary>
        public void Forget()
        {
            past.Clear();
            future.Clear();
        }

        public void Tell(string text, bool warn)
        {
            hint = text ?? (many ? "Ctrl+Enter: xong   Esc: bỏ" : "Enter: xong   Esc: bỏ   Tab: dòng kế tiếp");
            hintColor = warn && text != null ? Theme.Warn : Theme.Dim;
            Invalidate();
        }

        private void Changed()
        {
            // Accented letters arrive as a backspace and a new letter; quick changes belong together.
            if (past.Count == 0 || (DateTime.UtcNow - now.When).TotalMilliseconds > 700) past.Add(now);
            future.Clear();
            now = new Moment { Text = box.Text, Caret = box.SelectionStart, When = DateTime.UtcNow };
            Raise(TextEdited);
        }

        private bool GoBack(List<Moment> from, List<Moment> to)
        {
            if (from.Count == 0) return false;
            to.Add(now);
            now = from[from.Count - 1];
            now.When = DateTime.MinValue;
            from.RemoveAt(from.Count - 1);
            quiet = true;
            box.Text = now.Text;
            box.Select(Math.Min(now.Caret, now.Text.Length), 0);
            quiet = false;
            Raise(TextEdited);
            return true;
        }

        private bool OnKey(Keys k)
        {
            switch (k)
            {
                case Keys.Escape:
                    Raise(Cancelled);
                    return true;
                case Keys.Enter:
                    if (many) return false;
                    Raise(Accepted);
                    return true;
                case Keys.Control | Keys.Enter:
                    Raise(Accepted);
                    return true;
                case Keys.Tab:
                case Keys.Tab | Keys.Shift:
                    if (Step != null && !many) Step(k == Keys.Tab ? 1 : -1);
                    return true;
                case Keys.Control | Keys.Z:
                    return GoBack(past, future);
                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z:
                    return GoBack(future, past);
                case Keys.Control | Keys.A:
                    box.SelectAll();
                    return true;
                case Keys.Control | Keys.Back:
                    // The plain text box would insert a control character.
                    if (box.SelectionLength == 0)
                    {
                        int end = box.SelectionStart, start = end;
                        while (start > 0 && char.IsWhiteSpace(box.Text[start - 1])) start--;
                        while (start > 0 && !char.IsWhiteSpace(box.Text[start - 1])) start--;
                        box.Select(start, end - start);
                    }
                    box.SelectedText = "";
                    return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- place

        /// <summary>Goes next to an area without covering it, if there is any room for that.</summary>
        public void Place(Rectangle beside, Rectangle within)
        {
            int side = Theme.Px(30), pad = Theme.Px(9), line = many ? Theme.Px(74) : box.PreferredHeight;
            int text = Theme.Measure(box.Text + "mm", box.Font).Width, w = Math.Max(Theme.Px(330), Math.Min(Math.Max(beside.Width, text) + 2 * side + 3 * pad, within.Width - Theme.Px(20)));
            w = Math.Min(w, within.Width - Theme.Px(8));
            int hintHeight = Theme.MeasureHeight(hint, Theme.Small, w - 2 * pad) + Theme.Px(7), h = line + 2 * pad + hintHeight, gap = Theme.Px(12);
            int x = Math.Max(within.X + Theme.Px(4), Math.Min(within.Right - w - Theme.Px(4), beside.X - pad)), y = beside.Bottom + gap;
            if (y + h > within.Bottom) y = beside.Top - gap - h;
            if (y < within.Top) y = within.Bottom - h - Theme.Px(6);
            SetBounds(x, y, w, h);
            int inner = w - 2 * side - 2 * pad - Theme.Px(4);
            if (box.Width != inner)
            {
                // The text box does not scroll back by itself when it gets wider.
                int start = box.SelectionStart, length = box.SelectionLength;
                box.SetBounds(pad, pad, inner, line);
                box.Select(0, 0);
                box.ScrollToCaret();
                box.Select(start, length);
                box.ScrollToCaret();
            }
            else box.SetBounds(pad, pad, inner, line);
            ok.SetBounds(w - 2 * side - pad + Theme.Px(2), pad + (Math.Min(line, box.PreferredHeight) - side) / 2 + 1, side, side);
            cancel.SetBounds(ok.Right, ok.Top, side, side);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (Pen p = new Pen(Theme.Accent, Theme.Px(1.4))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            int pad = Theme.Px(9), top = box.Bottom + Theme.Px(5);
            using (Pen p = new Pen(Theme.Line)) g.DrawLine(p, pad, top, Width - pad, top);
            Theme.Write(g, hint, Theme.Small, new Rectangle(pad - 2, top + Theme.Px(3), Width - 2 * pad + 4, Height - top), hintColor, TextFormatFlags.WordBreak);
        }
    }
}
