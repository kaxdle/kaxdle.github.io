using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SuaPdf.Core;

namespace SuaPdf.UI
{
    /// <summary>The window: files, tools and keys. What happens to the text is in the other half of this class.</summary>
    internal sealed partial class MainForm : Form
    {
        private const string AppName = "SuaPDF";
        private const string Filter = "File PDF (*.pdf)|*.pdf|Mọi file|*.*";

        private static readonly FontLibrary fonts = new FontLibrary(FontLibrary.DefaultFolders);

        private readonly ToolTip tip = new ToolTip { InitialDelay = 450, ReshowDelay = 100, AutoPopDelay = 12000 };
        private readonly Bar bar;
        private readonly Notice notice = new Notice();
        private readonly Canvas canvas = new Canvas();
        private readonly SidePanel side;
        private readonly LineBox line;
        private readonly BarItem open, save, saveAs, undo, redo, pick, addText, cover, erase, see, previous, pageLabel, next, zoomOut, zoomLabel, zoomIn, fitWidth;
        private EditSession session;
        private string fileToOpen;
        private bool mayOverwrite;

        public MainForm(string file)
        {
            fileToOpen = file;
            Text = AppName;
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Normal;
            BackColor = Theme.Desk;
            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Theme.Px(1240), screen.Width * 9 / 10), Math.Min(Theme.Px(860), screen.Height * 9 / 10));
            MinimumSize = new Size(Math.Min(Theme.Px(720), screen.Width), Math.Min(Theme.Px(480), screen.Height));
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;
            try
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch (ArgumentException)
            {
                // Run from a network path; the default icon will do.
            }

            bar = new Bar(tip);
            open = Item(UI.Icon.Open, "Mở", "Mở file PDF (Ctrl+O)", OpenDialog);
            open.Important = true;
            save = Item(UI.Icon.Save, "Lưu", "Lưu (Ctrl+S)", delegate { Save(); });
            save.Important = true;
            saveAs = Item(UI.Icon.None, "Lưu thành…", "Lưu thành file khác (Ctrl+Shift+S)", delegate { SaveAs(); });
            saveAs.Label = 40;
            undo = Item(UI.Icon.Undo, "", "", Undo);
            undo.Gap = true;
            redo = Item(UI.Icon.Redo, "", "", Redo);
            pick = Item(UI.Icon.Edit, "Sửa chữ", "Bấm vào chữ để sửa, kéo để di chuyển", delegate { Use(Tool.Select); });
            pick.Gap = pick.Important = true;
            addText = Item(UI.Icon.AddText, "Thêm chữ", "Bấm vào chỗ trống trên trang để viết thêm", delegate { Use(Tool.AddText); });
            cover = Item(UI.Icon.Cover, "Che vùng", "Kéo một vùng để che bằng màu nền xung quanh", delegate { Use(Tool.Cover); });
            erase = Item(UI.Icon.Erase, "Xoá chữ trong vùng", "Kéo một vùng để xoá hẳn chữ nằm trong đó", delegate { Use(Tool.Erase); });
            see = Item(UI.Icon.See, "Nhìn xuyên", "Làm mờ hình và lớp phủ để thấy chữ nằm bên dưới (Ctrl+H)", ToggleThrough);
            see.Gap = see.Important = true;
            bar.Front.AddRange(new[] { open, save, saveAs, undo, redo, pick, addText, cover, erase, see });

            previous = Item(UI.Icon.Previous, "", "Trang trước (Page Up)", delegate { canvas.ShowPage(canvas.Current - 1); });
            pageLabel = Item(UI.Icon.None, "", "Tới trang…", GoToPage);
            pageLabel.Label = 54;
            next = Item(UI.Icon.Next, "", "Trang sau (Page Down)", delegate { canvas.ShowPage(canvas.Current + 1); });
            zoomOut = Item(UI.Icon.Minus, "", "Thu nhỏ (Ctrl+−)", delegate { canvas.ZoomStep(-1); });
            zoomOut.Gap = true;
            zoomLabel = Item(UI.Icon.None, "", "Về 100% (Ctrl+0)", delegate { canvas.ZoomTo(1, new Point(canvas.Port.Width / 2, canvas.Port.Height / 2)); });
            zoomLabel.Label = 48;
            zoomIn = Item(UI.Icon.Plus, "", "Phóng to (Ctrl++)", delegate { canvas.ZoomStep(1); });
            fitWidth = Item(UI.Icon.FitWidth, "", "Vừa chiều ngang (Ctrl+1)", delegate { canvas.FitWidth(); });
            bar.Back.AddRange(new[] { previous, pageLabel, next, zoomOut, zoomLabel, zoomIn, fitWidth });

            side = new SidePanel(tip);
            line = new LineBox(tip);
            canvas.Controls.Add(line);
            Controls.Add(canvas);
            Controls.Add(notice);
            Controls.Add(side);
            Controls.Add(bar);
            canvas.PaintOver += PaintOver;
            canvas.ViewChanged += delegate { ViewMoved(); };
            canvas.DrawFailed += delegate(int page, string why) { notice.Tell(Mood.Bad, "Không vẽ được trang " + (page + 1) + ": " + why); };
            SetUpEditing();
            UpdateBar();
            ShowSelection();
        }

        private static BarItem Item(Icon icon, string text, string hint, Action click) { return new BarItem { Icon = icon, Text = text, Tip = hint, Click = click }; }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            fonts.Reading.ContinueWith(delegate
            {
                try
                {
                    BeginInvoke((Action)FontsKnown);
                }
                catch (InvalidOperationException)
                {
                    // The window is gone already.
                }
            });
            string f = fileToOpen;
            fileToOpen = null;
            if (f != null) BeginInvoke((Action)delegate { OpenFile(f); });
        }

        private void UpdateBar()
        {
            bool any = session != null;
            string back = any ? session.UndoLabel : null, again = any ? session.RedoLabel : null;
            bool dirty = any && session.IsDirty;
            save.Enabled = dirty;
            saveAs.Enabled = any;
            undo.Enabled = back != null || (any && session.HasPending);
            undo.Tip = back == null ? "Hoàn tác (Ctrl+Z)" : "Hoàn tác: " + back + " (Ctrl+Z)";
            redo.Enabled = again != null;
            redo.Tip = again == null ? "Làm lại (Ctrl+Y)" : "Làm lại: " + again + " (Ctrl+Y)";
            foreach (BarItem i in new[] { pick, addText, cover, erase, see, zoomOut, zoomIn, zoomLabel, fitWidth }) i.Enabled = any;
            pick.On = any && tool == Tool.Select;
            addText.On = tool == Tool.AddText;
            cover.On = tool == Tool.Cover;
            erase.On = tool == Tool.Erase;
            see.On = any && canvas.Through;
            fitWidth.On = any && canvas.FitsWidth;
            int page = canvas.Current, count = any ? session.PageCount : 0;
            previous.Enabled = page > 0;
            next.Enabled = page >= 0 && page < count - 1;
            pageLabel.Enabled = count > 1;
            pageLabel.Text = any ? page + 1 + " / " + count : "";
            zoomLabel.Text = any ? Math.Round(canvas.Zoom * 100) + "%" : "";
            bar.Arrange();
            string title = any ? Path.GetFileName(session.Path) + (dirty ? " *" : "") + " - " + AppName : AppName;
            if (Text != title) Text = title;
        }

        private void GoToPage()
        {
            PopupPanel popup = new PopupPanel();
            NumberBox box = new NumberBox("Trang", 1, session.PageCount, 1, "/ " + session.PageCount) { Value = canvas.Current + 1 };
            box.SetBounds(Theme.Px(8), Theme.Px(8), Theme.Px(130), Theme.Px(30));
            box.Changed += delegate(double v) { canvas.ShowPage((int)Math.Round(v) - 1); };
            box.Done += delegate { popup.Close(); };
            popup.Content.Controls.Add(box);
            popup.Content.Size = new Size(Theme.Px(146), Theme.Px(46));
            popup.Open(bar, new Point(pageLabel.Bounds.X, pageLabel.Bounds.Bottom));
            box.Start();
        }

        // ---------------------------------------------------------------- files

        private void OpenDialog()
        {
            using (OpenFileDialog d = new OpenFileDialog { Filter = Filter })
                if (d.ShowDialog(this) == DialogResult.OK) OpenFile(d.FileName);
        }

        private void OpenFile(string path)
        {
            if (!MayLeave()) return;
            EditSession s;
            try
            {
                Cursor = Cursors.WaitCursor;
                s = LoadFile(path, File.ReadAllBytes(path), null);
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                Ask.Tell(this, "Không mở được file", Path.GetFileName(path) + "\n\n" + Explain(e));
                return;
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            if (s != null) Take(s);
        }

        /// <summary>Asks for the password as often as needed; null when the user gives up.</summary>
        private EditSession LoadFile(string path, byte[] data, string password)
        {
            while (true)
            {
                try
                {
                    return new EditSession(path, data, password, fonts);
                }
                catch (PdfPasswordException e)
                {
                    password = Ask.Password(this, e.Message, "Nhập mật khẩu để mở " + Path.GetFileName(path) + ".");
                    if (password == null) return null;
                }
            }
        }

        private void Take(EditSession s)
        {
            CloseDocument();
            session = s;
            mayOverwrite = false;
            canvas.Open(s);
            canvas.Focus();
            Use(Tool.Select);
            if (!s.Doc.CanModify) TellLocked();
            else if (s.Doc.IsSigned) notice.Tell(Mood.Warn, "File này có chữ ký số. Sửa và lưu lại thì chữ ký không còn hợp lệ nữa.", "Đã hiểu", delegate { }, null, null);
            else if (s.Doc.WasRepaired) notice.Tell(Mood.Info, "File bị hỏng phần mục lục bên trong và đã được dựng lại. Lưu một lần là file lành hẳn.");
            else notice.Clear();
        }

        private void TellLocked()
        {
            notice.Tell(Mood.Warn, "Người tạo file đã khoá không cho sửa. Cần mật khẩu quản lý mới sửa được.", "Nhập mật khẩu", delegate
            {
                string p = Ask.Password(this, "Mật khẩu quản lý", "Đây là mật khẩu cho phép sửa, có thể khác mật khẩu để mở file.");
                if (p == null) return;
                try
                {
                    EditSession s = new EditSession(session.Path, session.Doc.Data, p, fonts);
                    if (s.Doc.CanModify)
                    {
                        Take(s);
                        return;
                    }
                }
                catch (PdfPasswordException)
                {
                }
                TellLocked();
                Ask.Tell(this, "Mật khẩu chưa đúng", "Mật khẩu này không cho phép sửa file.");
            }, null, null);
        }

        private void CloseDocument()
        {
            ForgetSelection();
            canvas.Close();
            canvas.Through = false;
            session = null;
        }

        /// <summary>Offers to save; false when the user wants to stay.</summary>
        private bool MayLeave()
        {
            if (session == null) return true;
            Settle();
            if (!session.IsDirty) return true;
            int a = Ask.Choose(this, "Lưu thay đổi trong " + Path.GetFileName(session.Path) + "?", "", "Lưu", "Không lưu", "Huỷ");
            return a == 1 || (a == 0 && Save());
        }

        private bool Save()
        {
            if (session == null) return false;
            Settle();
            if (!session.IsDirty) return true;
            if (!mayOverwrite)
            {
                int a = Ask.Choose(this, "Ghi đè lên file gốc?", "File gốc sẽ được thay bằng bản đã sửa. Chọn “Lưu thành file mới” nếu muốn giữ lại bản cũ.", "Ghi đè", "Lưu thành file mới", "Huỷ");
                if (a == 1) return SaveAs();
                if (a != 0) return false;
            }
            return Write(session.Path);
        }

        private bool SaveAs()
        {
            if (session == null) return false;
            Settle();
            string name = Path.GetFileNameWithoutExtension(session.Path);
            using (SaveFileDialog d = new SaveFileDialog { Filter = Filter, DefaultExt = "pdf", FileName = name + (mayOverwrite ? "" : " (đã sửa)") + ".pdf", InitialDirectory = Path.GetDirectoryName(session.Path) })
                return d.ShowDialog(this) == DialogResult.OK && Write(d.FileName);
        }

        private bool Write(string path)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                session.Save(path);
            }
            catch (Exception e)
            {
                Cursor = Cursors.Default;
                if (!Expected(e)) throw;
                string why = e is PdfException ? e.Message
                    // When Defender protects the folder, Windows says that the new file cannot be found.
                    : e is UnauthorizedAccessException || e is FileNotFoundException ? "Windows không cho ghi vào thư mục này. File hoặc thư mục có thể chỉ cho đọc, hoặc mục “Controlled folder access” của Windows Security đang bật và chưa cho phép SuaPDF."
                    : e is DirectoryNotFoundException ? "Không còn thấy thư mục này. Ổ đĩa hoặc USB có thể đã bị rút ra."
                    : "File có thể đang mở trong chương trình khác.\n" + Explain(e);
                return Ask.Choose(this, "Chưa lưu được", why, "Lưu chỗ khác…", "Huỷ") == 0 && SaveAs();
            }
            finally
            {
                Cursor = Cursors.Default;
            }
            mayOverwrite = true;
            UpdateBar();
            notice.Tell(Mood.Info, "Đã lưu " + path);
            return true;
        }

        private static bool Expected(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is PdfException || e is OutOfMemoryException || e is NotSupportedException || e is ArgumentException;
        }

        private static string Explain(Exception e)
        {
            if (e is OutOfMemoryException) return "File quá lớn so với bộ nhớ còn trống.";
            if (e is UnauthorizedAccessException) return "Windows không cho đọc file này.";
            return e.Message;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel && !MayLeave()) e.Cancel = true;
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effect = f != null && f.Length == 1 ? DragDropEffects.Copy : DragDropEffects.None;
            base.OnDragEnter(e);
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
            // The program that the file comes from waits until this returns.
            if (f != null && f.Length > 0) BeginInvoke((Action)delegate { OpenFile(f[0]); });
            base.OnDragDrop(e);
        }

        // ---------------------------------------------------------------- keys

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            return OnKey(k) || base.ProcessCmdKey(ref m, k);
        }

        private bool OnKey(Keys k)
        {
            if (side.FontBox.DroppedDown) return false;
            switch (k)
            {
                case Keys.Control | Keys.O:
                    OpenDialog();
                    return true;
                case Keys.Control | Keys.S:
                    Save();
                    return true;
                case Keys.Control | Keys.Shift | Keys.S:
                    SaveAs();
                    return true;
            }
            if (session == null) return false;
            bool typing = !canvas.Focused;
            switch (k)
            {
                case Keys.Control | Keys.Z:
                    Undo();
                    return true;
                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z:
                    Redo();
                    return true;
                case Keys.Control | Keys.H:
                    ToggleThrough();
                    return true;
                case Keys.Control | Keys.B:
                case Keys.Control | Keys.I:
                    Style(k == (Keys.Control | Keys.B));
                    return true;
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Shift | Keys.Oemplus:
                case Keys.Control | Keys.Add:
                    canvas.ZoomStep(1);
                    return true;
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract:
                    canvas.ZoomStep(-1);
                    return true;
                case Keys.Control | Keys.D0:
                case Keys.Control | Keys.NumPad0:
                    zoomLabel.Click();
                    return true;
                case Keys.Control | Keys.D1:
                case Keys.Control | Keys.NumPad1:
                    canvas.FitWidth();
                    return true;
                case Keys.PageDown:
                    canvas.ScrollBy(0, canvas.Port.Height * 9 / 10);
                    return true;
                case Keys.PageUp:
                    canvas.ScrollBy(0, -canvas.Port.Height * 9 / 10);
                    return true;
                case Keys.Control | Keys.Home:
                    canvas.ShowPage(0);
                    return true;
                case Keys.Control | Keys.End:
                    canvas.ShowPage(session.PageCount - 1);
                    return true;
                case Keys.Control | Keys.Delete:
                    Delete();
                    return true;
                case Keys.Escape:
                    return Escape();
                case Keys.Alt | Keys.Left:
                case Keys.Alt | Keys.Right:
                case Keys.Alt | Keys.Up:
                case Keys.Alt | Keys.Down:
                    return Nudge(k & Keys.KeyCode, 0.5);
            }
            if (typing) return false;
            switch (k)
            {
                case Keys.Delete:
                case Keys.Back:
                    Delete();
                    return true;
                case Keys.Control | Keys.C:
                    CopyText();
                    return true;
                case Keys.Control | Keys.A:
                    SelectPage();
                    return true;
                case Keys.Enter:
                    return OpenLineBox();
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                    if (Nudge(k, 1)) return true;
                    int step = Theme.Px(40);
                    canvas.ScrollBy(k == Keys.Left ? -step : k == Keys.Right ? step : 0, k == Keys.Up ? -step : k == Keys.Down ? step : 0);
                    return true;
                case Keys.Shift | Keys.Left:
                case Keys.Shift | Keys.Right:
                case Keys.Shift | Keys.Up:
                case Keys.Shift | Keys.Down:
                    return Nudge(k & Keys.KeyCode, 10);
                case Keys.Home:
                    canvas.ShowPage(canvas.Current);
                    return true;
            }
            return false;
        }
    }
}
