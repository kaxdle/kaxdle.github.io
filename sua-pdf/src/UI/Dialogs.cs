using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>A small window with a question. Enter takes the marked answer, at first the leftmost one, and Esc none.</summary>
    internal sealed class Ask : Form
    {
        private int answer = -1, marked;
        private readonly FlatButton[] buttons;
        private readonly TextBox input;

        private Ask(string heading, string text, bool password, string[] answers)
        {
            Text = "SuaPDF";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            KeyPreview = true;
            int x = Theme.Px(22), w = Theme.Px(430), y = Theme.Px(20);
            Label h = new Label { Text = heading, Font = new Font("Segoe UI", 11.25f), ForeColor = Theme.Text, UseMnemonic = false };
            h.SetBounds(x, y, w, Theme.MeasureHeight(heading, h.Font, w) + Theme.Px(2));
            Controls.Add(h);
            y = h.Bottom + Theme.Px(6);
            if (text.Length > 0)
            {
                Label t = new Label { Text = text, Font = Theme.Normal, ForeColor = Theme.Dim, UseMnemonic = false };
                t.SetBounds(x, y, w, Theme.MeasureHeight(text, t.Font, w) + Theme.Px(4));
                Controls.Add(t);
                y = t.Bottom + Theme.Px(6);
            }
            if (password)
            {
                input = new TextBox { UseSystemPasswordChar = true, Font = new Font("Segoe UI", 11f) };
                input.SetBounds(x, y, w, input.PreferredHeight);
                Controls.Add(input);
                y = input.Bottom + Theme.Px(8);
            }
            y += Theme.Px(10);
            int right = x + w;
            buttons = new FlatButton[answers.Length];
            for (int i = answers.Length - 1; i >= 0; i--)
            {
                int n = i;
                FlatButton b = new FlatButton(UI.Icon.None, answers[i], delegate { Close(n); }) { Primary = i == 0 };
                int bw = Math.Max(Theme.Px(84), b.Fit);
                right -= bw;
                b.SetBounds(right, y, bw, Theme.Px(32));
                right -= Theme.Px(8);
                Controls.Add(b);
                buttons[i] = b;
            }
            ClientSize = new Size(w + 2 * x, y + Theme.Px(32) + Theme.Px(18));
        }

        private void Close(int n)
        {
            answer = n;
            DialogResult = DialogResult.OK;
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == Keys.Enter)
            {
                Close(marked);
                return true;
            }
            bool arrows = input == null;
            if (k == Keys.Tab || (arrows && k == Keys.Right))
            {
                Mark(1);
                return true;
            }
            if (k == (Keys.Shift | Keys.Tab) || (arrows && k == Keys.Left))
            {
                Mark(-1);
                return true;
            }
            if (k == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            return base.ProcessCmdKey(ref m, k);
        }

        private void Mark(int by)
        {
            marked = (marked + by + buttons.Length) % buttons.Length;
            for (int i = 0; i < buttons.Length; i++)
            {
                buttons[i].Primary = i == marked;
                buttons[i].Invalidate();
            }
        }

        /// <summary>Index of the answer, or -1 when the window was just closed.</summary>
        public static int Choose(IWin32Window owner, string heading, string text, params string[] answers)
        {
            using (Ask a = new Ask(heading, text, false, answers))
            {
                a.ShowDialog(owner);
                Redraw(owner);
                return a.answer;
            }
        }

        public static void Tell(IWin32Window owner, string heading, string text) { Choose(owner, heading, text, "Đóng"); }

        /// <summary>Null when the user gave up.</summary>
        public static string Password(IWin32Window owner, string heading, string text)
        {
            using (Ask a = new Ask(heading, text, true, new[] { "Mở", "Huỷ" }))
            {
                a.Shown += delegate { a.input.Focus(); };
                a.ShowDialog(owner);
                Redraw(owner);
                return a.answer == 0 ? a.input.Text : null;
            }
        }

        /// <summary>
        /// When the window below was moved or resized while the dialog was open, for instance because the screen
        /// changed, Windows leaves a stale picture of it where the dialog was.
        /// </summary>
        public static void Redraw(IWin32Window owner)
        {
            Control c = owner as Control;
            if (c != null) c.Invalidate(true);
        }
    }

    /// <summary>Runs something long on another thread while a bar shows how far it is.</summary>
    internal sealed class Wait : Form
    {
        private readonly ProgressBar bar = new ProgressBar { Maximum = 1000 };
        private readonly Func<Func<double, bool>, int> work;
        private volatile bool stop;
        private bool finished;
        private int result;
        private Exception error;

        private Wait(string text, Func<Func<double, bool>, int> work)
        {
            this.work = work;
            Text = "SuaPDF";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            int x = Theme.Px(22), w = Theme.Px(360);
            Label t = new Label { Text = text, Font = Theme.Normal, ForeColor = Theme.Text, UseMnemonic = false };
            t.SetBounds(x, Theme.Px(18), w, Theme.Px(22));
            bar.SetBounds(x, Theme.Px(46), w, Theme.Px(14));
            FlatButton cancel = new FlatButton(UI.Icon.None, "Dừng", delegate { stop = true; });
            cancel.SetBounds(x + w - Theme.Px(84), Theme.Px(74), Theme.Px(84), Theme.Px(30));
            Controls.AddRange(new Control[] { t, bar, cancel });
            ClientSize = new Size(w + 2 * x, Theme.Px(120));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            new Thread(delegate()
            {
                try
                {
                    result = work(Report);
                }
                catch (Exception x)
                {
                    error = x;
                }
                BeginInvoke((Action)delegate
                {
                    finished = true;
                    Close();
                });
            }, 4 << 20) { IsBackground = true }.Start();
        }

        private bool Report(double part)
        {
            int v = (int)(1000 * Math.Max(0, Math.Min(1, part)));
            BeginInvoke((Action)delegate { bar.Value = v; });
            return !stop;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!finished)
            {
                stop = true;
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        /// <param name="work">Gets a function to report progress from 0 to 1 with; that one returns false when the user wants to stop.</param>
        public static int Run(IWin32Window owner, string text, Func<Func<double, bool>, int> work)
        {
            using (Wait w = new Wait(text, work))
            {
                w.ShowDialog(owner);
                Ask.Redraw(owner);
                if (w.error != null) throw w.error;
                return w.result;
            }
        }
    }
}
