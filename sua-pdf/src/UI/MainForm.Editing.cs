using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;
using SuaPdf.Core;
using Matrix = SuaPdf.Core.Matrix;

namespace SuaPdf.UI
{
    /// <summary>
    /// Selecting and changing things on the page. There is at most one change in progress; it shows on the
    /// page at once and becomes one step of the undo history when the user goes on to something else.
    /// </summary>
    internal sealed partial class MainForm
    {
        private enum Tool
        {
            Select,
            AddText,
            Cover,
            Erase
        }

        private enum Drag
        {
            None,

            /// <summary>The button is down on something, which may still turn out to be a click.</summary>
            Press,
            Move,
            Scale,
            Turn,
            Area
        }

        /// <summary>Text that is being written on the page, either new or over the picture of a scanned line.</summary>
        private sealed class Writing
        {
            public PointD At;
            public double Angle, Size = 12, Alpha = 1;
            public string Text = "", Family;
            public bool Bold, Italic, Started;
            public FontFace Face;
            public int Color, Paper;

            /// <summary>The invisible line behind the scan; null for new text.</summary>
            public TextLine Over;
        }

        private Tool tool;

        /// <summary>The page that the selection is on, as it was before the change in progress.</summary>
        private PageModel model;
        private List<Layer> chosen = new List<Layer>(), layers = new List<Layer>();
        private LineChange change = new LineChange();
        private string kind = "";
        private Edge keep;
        private bool fitWidth2;
        private List<Quad> outlines = new List<Quad>();
        private Writing writing;
        private EditResult result;
        private PointD lastSpot;

        /// <summary>The first of the selected things as it was when it was selected, and all that was done to it since.</summary>
        private Layer origin;
        private LineChange total;

        /// <summary>Stands for the latest search for the same thing on other pages; the result of an older one is of no interest.</summary>
        private object offer;

        private PageModel brushModel;
        private TextLine brushLine;

        private Layer hover;
        private int hoverPage = -1;
        private bool autoThrough, stale;
        private readonly System.Windows.Forms.Timer soon = new System.Windows.Forms.Timer { Interval = 25 }, calm = new System.Windows.Forms.Timer { Interval = 900 };

        private Drag drag;
        private Spot pressed, dragged;
        private bool wasChosen;
        private int corner;
        private readonly List<PointD[]> guides = new List<PointD[]>();

        private int Page { get { return model == null ? -1 : model.Page.Index; } }
        private bool Locked { get { return session != null && !session.Doc.CanModify; } }

        private void SetUpEditing()
        {
            canvas.SpotDown += OnDown;
            canvas.SpotMove += OnMove;
            canvas.SpotUp += OnUp;
            canvas.Drawn += delegate(int page)
            {
                // Read the page ahead of time, so that the first click does not have to wait.
                EditSession s = session;
                if (s != null && s.ModelIfReady(page) == null) ThreadPool.QueueUserWorkItem(delegate { ReadAhead(s, page); });
            };
            canvas.MouseLeave += delegate { SetHover(null, -1); };
            soon.Tick += delegate
            {
                // Nothing is gained by changes that come faster than they can be drawn.
                if (session != null && Page >= 0 && !canvas.UpToDate(Page)) return;
                soon.Stop();
                if (stale) Guard(PreviewNow);
            };
            calm.Tick += delegate
            {
                calm.Stop();
                if (kind == "Di chuyển" && drag == Drag.None) Guard(Settle);
            };
            line.TextEdited += OnTyped;
            line.Accepted += delegate { Guard(delegate { Settle(); Deselect(); }); };
            line.Cancelled += delegate { Escape(); };
            line.Step += delegate(int by) { Guard(delegate { StepLine(by); }); };
            line.Wheel += delegate(int delta, Point at) { canvas.Wheel(delta, at); };

            side.Pressed += delegate(string what) { Guard(delegate { OnCommand(what); }); };
            side.FontPicked += delegate(FontChoice c) { Guard(delegate { PickFont(c); }); };
            side.FontBox.DropDown += delegate
            {
                if (!shortList) return;
                session.Fonts.Reading.Wait();
                FillFonts();
            };
            side.FontBox.DropDownClosed += delegate
            {
                // What is typed next belongs on the page, not into the list. Windows is still busy with closing it.
                BeginInvoke((Action)delegate { if (side.FontBox.Focused && !side.FontBox.DroppedDown) Refocus(); });
            };
            side.SizeBox.Changed += delegate(double v) { Guard(delegate { SetSize(v); }); };
            side.AngleBox.Changed += delegate(double v) { Guard(delegate { SetAngle(v); }); };
            side.SizeBox.Done += Refocus;
            side.AngleBox.Done += Refocus;
            side.Ink.Picked += delegate(int c)
            {
                Guard(delegate
                {
                    if (writing != null) Rewrite(delegate { writing.Color = c; });
                    else Alter("Đổi màu", delegate(LineChange x) { x.Color = c; });
                    // Settling an earlier change shows the old values in the panel again.
                    side.Ink.Value = c;
                });
            };
            side.Alpha.Sliding += delegate(int v)
            {
                Guard(delegate
                {
                    if (writing != null) Rewrite(delegate { writing.Alpha = v / 100.0; });
                    else Alter("Đổi độ đậm", delegate(LineChange x) { x.Alpha = v / 100.0; });
                    side.SetAlpha(v / 100.0);
                });
            };
            side.Keep.Picked += delegate(int i)
            {
                keep = (Edge)i;
                change.Keep = keep;
                Again();
            };
            side.FitChanged += delegate(bool on)
            {
                fitWidth2 = on;
                change.FitWidth = on;
                Again();
            };
            side.Layers.Picked += delegate(Layer l)
            {
                Guard(delegate
                {
                    Layer now = Current(l);
                    if (now != null) Choose(session.Model(Page), now, -1);
                });
            };
        }

        private static void ReadAhead(EditSession s, int page)
        {
            try
            {
                s.Model(page);
            }
            catch (Exception)
            {
                // The same problem will come up, and be reported, when the page is clicked.
            }
        }

        /// <summary>Runs something the user asked for and reports trouble without losing the document.</summary>
        private void Guard(Action a)
        {
            if (session == null) return;
            try
            {
                a();
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException) throw;
                stale = false;
                session.Drop();
                notice.Tell(Mood.Bad, "Thao tác này không thực hiện được: " + e.Message);
                ForgetSelection();
                canvas.Reload();
                canvas.Invalidate();
            }
            UpdateBar();
        }

        private void Refocus()
        {
            if (line.Visible) line.Focus();
            else canvas.Focus();
        }

        // ---------------------------------------------------------------- tools

        private void Use(Tool t)
        {
            if (session == null) return;
            if (Locked && t != Tool.Select)
            {
                TellLocked();
                t = Tool.Select;
            }
            Guard(delegate
            {
                Settle();
                Deselect();
                EndBrush();
                tool = t;
                if (t == Tool.AddText) notice.Tell(Mood.Info, "Bấm vào chỗ muốn viết thêm chữ.");
                else if (t == Tool.Cover) notice.Tell(Mood.Info, "Kéo một vùng để che. Màu che lấy theo nền xung quanh, sau đó đổi được.");
                else if (t == Tool.Erase) notice.Tell(Mood.Info, "Kéo một vùng để xoá hẳn chữ nằm trong đó. Hình ảnh không bị ảnh hưởng.");
                else if (!Locked) notice.Clear();
                canvas.Cursor = t == Tool.Select ? Cursors.Default : Cursors.Cross;
            });
        }

        private void ToggleThrough()
        {
            if (session == null) return;
            autoThrough = false;
            canvas.Through = !canvas.Through;
            UpdateBar();
        }

        private bool Escape()
        {
            if (session == null) return false;
            if (drag != Drag.None)
            {
                drag = Drag.None;
                session.Drop();
                ResetChange();
                canvas.Reload();
                canvas.Invalidate();
                return true;
            }
            if (brushLine != null)
            {
                EndBrush();
                notice.Clear();
                return true;
            }
            if (chosen.Count > 0 || writing != null)
            {
                soon.Stop();
                stale = false;
                session.Drop();
                Deselect();
                canvas.Reload();
                UpdateBar();
                return true;
            }
            if (tool != Tool.Select)
            {
                Use(Tool.Select);
                return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- selection

        private void ForgetSelection()
        {
            soon.Stop();
            calm.Stop();
            stale = false;
            drag = Drag.None;
            writing = null;
            chosen = new List<Layer>();
            layers = new List<Layer>();
            outlines = new List<Quad>();
            origin = null;
            total = null;
            result = null;
            model = null;
            hover = null;
            hoverPage = -1;
            brushModel = null;
            brushLine = null;
            colors = null;
            named = null;
            guides.Clear();
            ResetChange();
            // Windows would hand the keyboard to the next box it finds, the font size for instance.
            if (line.Typing) canvas.Focus();
            line.Visible = false;
            ShowSelection();
        }

        /// <summary>Lets go of the selection; the change in progress has to be settled or dropped before.</summary>
        private void Deselect()
        {
            bool focus = line.Typing;
            writing = null;
            chosen = new List<Layer>();
            layers = new List<Layer>();
            outlines = new List<Quad>();
            origin = null;
            total = null;
            colors = null;
            guides.Clear();
            ResetChange();
            line.Visible = false;
            if (focus) canvas.Focus();
            if (autoThrough)
            {
                autoThrough = false;
                canvas.Through = false;
            }
            ShowSelection();
            canvas.Invalidate();
        }

        private void ResetChange()
        {
            change = new LineChange { Keep = keep, FitWidth = fitWidth2 };
            kind = "";
            quick = null;
        }

        /// <param name="caret">Where in the text to put the caret; -1 selects the whole text.</param>
        private void Choose(PageModel m, Layer l, int caret)
        {
            Settle();
            m = session.Model(m.Page.Index);
            keep = Edge.Auto;
            fitWidth2 = false;
            model = m;
            chosen = new List<Layer> { l };
            origin = l;
            total = new LineChange();
            writing = null;
            ResetChange();
            outlines = new List<Quad> { l.Box };
            // What was recognised on a scanned page often lies below the picture, but it is the picture that has to be seen then.
            bool under = l.Line != null && !l.Line.Invisible && (l.Covered || l.Line.Covered);
            if (under && !canvas.Through)
            {
                canvas.Through = true;
                autoThrough = true;
            }
            else if (!under && autoThrough)
            {
                autoThrough = false;
                canvas.Through = false;
            }
            if (l.Line != null && l.Line.Invisible) writing = OverScan(m, l.Line);
            ShowSelection();
            if (caret >= -1) ShowLineBox(caret);
            else line.Visible = false;
            canvas.Invalidate();
        }

        private void ShowLineBox(int caret)
        {
            TextLine l = chosen.Count == 1 ? chosen[0].Line : null;
            if (l == null || Locked)
            {
                line.Visible = false;
                if (!canvas.Focused) canvas.Focus();
                return;
            }
            line.Open(l.Text, Math.Max(0, caret), caret < 0 ? l.Text.Length : 0, false);
            if (l.Broken.Length > 0) line.Tell("File thiếu hình của “" + l.Broken + "” nên trang không hiện được. Bấm “Vẽ lại ký tự bị mất” ở bên phải.", true);
            PlaceLineBox();
            canvas.Reveal(Rectangle.Union(line.Bounds, SelectionArea()));
        }

        private bool OpenLineBox()
        {
            if (chosen.Count != 1 || chosen[0].Line == null) return false;
            ShowLineBox(-1);
            return true;
        }

        /// <summary>The selection in client pixels.</summary>
        private Rectangle SelectionArea()
        {
            RectD r = RectD.Empty;
            Matrix m = canvas.ToClient(Page);
            foreach (Quad q in outlines) r.Add(q.Transform(m).Bounds);
            if (r.IsEmpty) r.Add(m.Apply(writing != null ? writing.At : lastSpot));
            return Rectangle.FromLTRB((int)r.X0, (int)r.Y0, (int)Math.Ceiling(r.X1), (int)Math.Ceiling(r.Y1));
        }

        private void PlaceLineBox()
        {
            if (line.Visible && Page >= 0) line.Place(SelectionArea(), canvas.Port);
        }

        private void ViewMoved()
        {
            PlaceLineBox();
            UpdateBar();
        }

        private void SelectPage()
        {
            Guard(delegate
            {
                Settle();
                PageModel m = session.Model(canvas.Current);
                RectD b = m.Page.Box.Inflate(1);
                ChooseMany(m, Picking.Inside(m, Quad.FromRect(b, Matrix.Identity)).FindAll(delegate(Layer l) { return l.Line != null; }));
            });
        }

        private void ChooseMany(PageModel m, List<Layer> list)
        {
            if (list.Count == 1)
            {
                Choose(m, list[0], -2);
                canvas.Focus();
                return;
            }
            Deselect();
            if (list.Count == 0) return;
            keep = Edge.Auto;
            fitWidth2 = false;
            ResetChange();
            model = m;
            chosen = list;
            outlines = list.ConvertAll(delegate(Layer l) { return l.Box; });
            canvas.Focus();
            ShowSelection();
            canvas.Invalidate();
        }

        private void CopyText()
        {
            List<string> t = new List<string>();
            foreach (Layer l in chosen)
                if (l.Line != null) t.Add(l.Line.Text);
            if (t.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, t.ToArray()));
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                notice.Tell(Mood.Warn, "Chương trình khác đang giữ khay nhớ tạm, hãy thử lại.");
            }
        }

        /// <summary>Goes on to the line that comes next for whoever reads the page, or back to the one before.</summary>
        private void StepLine(int by)
        {
            if (chosen.Count != 1 || chosen[0].Line == null) return;
            PointD from = chosen[0].Line.Origin;
            double size = chosen[0].Line.Size;
            Settle();
            PageModel m = session.Model(Page);
            List<Layer> all = new List<Layer>();
            foreach (TextLine l in m.Lines)
                if (!l.Hidden && l.Text.Trim().Length > 0) all.Add(new Layer(l) { Covered = l.Covered });
            if (all.Count == 0) return;
            Matrix d = m.Page.ToDisplay;
            all.Sort(delegate(Layer a, Layer b) { return InOrder(d.Apply(a.Line.Origin), d.Apply(b.Line.Origin), Math.Min(a.Line.Size, b.Line.Size)); });
            int i = chosen.Count == 1 ? all.FindIndex(delegate(Layer l) { return l.Is(chosen[0]); }) : -1;
            if (i < 0)
            {
                // It was deleted, or written anew over a scanned page: go on from its place.
                PointD place = d.Apply(from) + new PointD(size / 2, 0);
                i = all.FindLastIndex(delegate(Layer l) { return InOrder(d.Apply(l.Line.Origin), place, Math.Min(l.Line.Size, size)) <= 0; });
                if (by < 0 && (i < 0 || (all[i].Line.Origin - from).Length > size)) i++;
            }
            Choose(m, all[(i + by + all.Count) % all.Count], -1);
        }

        private static int InOrder(PointD a, PointD b, double size) { return Math.Abs(a.Y - b.Y) > 0.4 * size ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X); }

        // ---------------------------------------------------------------- the change in progress

        private void OnTyped()
        {
            Guard(delegate
            {
                if (writing != null)
                {
                    Rewrite(delegate { writing.Text = line.Value; });
                    return;
                }
                if (chosen.Count != 1) return;
                Alter("Sửa chữ", delegate(LineChange c) { c.Text = line.Value == chosen[0].Line.Text ? null : line.Value; });
            });
        }

        /// <summary>Adds to the change in progress, or starts another one when it is of a different kind.</summary>
        private void Alter(string what, Action<LineChange> set)
        {
            if (chosen.Count == 0) return;
            if (Locked)
            {
                TellLocked();
                return;
            }
            if (kind.Length > 0 && kind != what) Settle();
            if (chosen.Count == 0) return;
            kind = what;
            set(change);
            stale = true;
            soon.Start();
        }

        /// <summary>Shows the change again after an option was changed.</summary>
        private void Again()
        {
            if (kind.Length == 0 || chosen.Count == 0) return;
            stale = true;
            soon.Start();
        }

        private void PreviewNow()
        {
            stale = false;
            soon.Stop();
            if (writing != null)
            {
                ShowWriting();
                return;
            }
            if (chosen.Count == 0) return;
            if (change.IsEmpty)
            {
                session.Drop();
                result = null;
                outlines = chosen.ConvertAll(delegate(Layer l) { return l.Box; });
            }
            else
            {
                result = session.Preview(model, delegate(PageEditor e)
                {
                    foreach (Layer l in chosen)
                        if (l.Line != null) e.ChangeLine(l.Line, change);
                        else e.ChangeShape(l.Shape, change);
                });
                bool moved = change.Text == null && change.Scale == 1 && change.Font == null && change.Own == null && !change.Respace;
                // The mouse knows better where they are.
                if (drag == Drag.None) outlines = moved ? chosen.ConvertAll(delegate(Layer l) { return l.Box.Transform(change.Move); }) : Find(session.Model(Page), result).ConvertAll(delegate(Layer l) { return l.Box; });
            }
            canvas.Reload();
            canvas.Invalidate();
            if (drag == Drag.None)
            {
                if (line.Visible)
                {
                    line.Tell(result == null || result.Notes.Count == 0 ? null : Said(result.Notes), true);
                    PlaceLineBox();
                }
                else if (result != null && result.Notes.Count > 0) notice.Tell(Mood.Warn, Said(result.Notes));
            }
            UpdateBar();
        }

        /// <summary>What there is to say about fonts, everything once and not too much of it.</summary>
        private static string Said(List<string> notes)
        {
            List<string> r = new List<string>();
            foreach (string s in notes)
                if (!r.Contains(s)) r.Add(s);
            int more = r.Count - 3;
            if (more > 0) r.RemoveRange(3, more);
            return string.Join(". ", r.ToArray()) + (more > 0 ? ". Còn " + more + " chỗ tương tự." : ".");
        }

        /// <summary>Finds what was selected in the page as it is after the change.</summary>
        private List<Layer> Find(PageModel now, EditResult after)
        {
            List<Layer> r = new List<Layer>();
            foreach (Layer old in chosen)
            {
                Layer n = null;
                if (old.Line == null)
                {
                    ShapeItem s = chosen.Count == 1 && after != null ? after.FindShape(now) : null;
                    n = s != null ? new Layer(s) : Picking.Moved(now, old.Shape, change.Move);
                }
                else if (chosen.Count == 1)
                {
                    TextLine l = change.Text != null && LineIsBlank(change.Text) ? null : after.FindLine(now);
                    if (l != null) n = new Layer(l) { Covered = l.Covered };
                }
                else n = Picking.Moved(now, old.Line, change.Move);
                if (n != null) r.Add(n);
            }
            return r;
        }

        private static bool LineIsBlank(string s) { return s.Trim().Length == 0; }

        /// <summary>Makes the change in progress final and carries the selection over to the new page contents.</summary>
        private void Settle()
        {
            if (session == null) return;
            calm.Stop();
            // A number that was typed but not confirmed belongs to the selection, not to what comes next.
            side.SizeBox.Take();
            side.AngleBox.Take();
            side.HueBox.Take();
            FinishColors();
            if (stale) PreviewNow();
            if (writing != null)
            {
                SettleWriting();
                return;
            }
            if (!session.HasPending)
            {
                if (kind.Length > 0) ResetChange();
                return;
            }
            string label = kind;
            session.Keep(label);
            SetHover(null, -1);
            PageModel now = session.Model(Page);
            List<Layer> found = Find(now, result);
            if (total != null) total = Together(total, change);
            // On other pages it goes to the very same place, however it got there.
            if (total != null && total.Picture != null && !total.SamePlace && found.Count == 1) total.Place = found[0].Shape.State.Ctm;
            Layer first = origin;
            LineChange done = total;
            model = now;
            chosen = found;
            outlines = found.ConvertAll(delegate(Layer l) { return l.Box; });
            ResetChange();
            layers = Picking.At(now, lastSpot, Reach(Page));
            if (found.Count == 0) Deselect();
            else ShowSelection();
            if (line.Visible && chosen.Count == 1 && chosen[0].Line != null && line.Value != chosen[0].Line.Text && !line.Typing) line.Visible = false;
            canvas.Invalidate();
            UpdateBar();
            string verb = label == "Sửa chữ" ? "Sửa" : label == NewPicture ? "Thay" : label == NewColors ? "Đổi màu" : null;
            if (first != null && verb != null) OfferEverywhere(first, done, Page, verb);
        }

        /// <summary>Two changes to the same thing, one after the other, as one.</summary>
        private static LineChange Together(LineChange a, LineChange b)
        {
            return new LineChange
            {
                Text = b.Text ?? a.Text,
                Picture = b.Picture ?? a.Picture,
                SamePlace = b.Picture == null ? a.SamePlace : b.SamePlace && (a.Picture == null || a.SamePlace),
                Move = a.Move * b.Move,
                Scale = a.Scale * b.Scale,
                Font = b.Font ?? (b.Own == null ? a.Font : null),
                Own = b.Own ?? (b.Font == null ? a.Own : null),
                Color = b.Color >= 0 ? b.Color : a.Color,
                Alpha = b.Alpha >= 0 ? b.Alpha : a.Alpha,
                Keep = b.Keep,
                FitWidth = b.FitWidth,
                Respace = a.Respace || b.Respace,
                ToFront = a.ToFront || b.ToFront
            };
        }

        private Layer Current(Layer l)
        {
            // Settling the change in progress replaces the objects of the page.
            Settle();
            PageModel m = session.Model(Page);
            if (l.Line != null && m.Lines.Contains(l.Line)) return l;
            if (l.Shape != null && m.Shapes.Contains(l.Shape)) return l;
            return l.Line != null ? Picking.Moved(m, l.Line, Matrix.Identity) : Picking.Moved(m, l.Shape, Matrix.Identity);
        }

        private void Undo()
        {
            if (session == null) return;
            Guard(delegate
            {
                // As a step of its own, the change in progress can be brought back again.
                Settle();
                AfterHistory(session.Undo());
            });
        }

        private void Redo()
        {
            if (session == null) return;
            Guard(delegate
            {
                Settle();
                AfterHistory(session.Redo());
            });
        }

        private void AfterHistory(int[] pages)
        {
            offer = null;
            EndBrush();
            Deselect();
            SetHover(null, -1);
            notice.Clear();
            canvas.Reload();
            if (pages != null && pages.Length > 0 && Array.IndexOf(pages, canvas.Current) < 0) canvas.ShowPage(pages[0]);
        }

        // ---------------------------------------------------------------- commands

        private void OnCommand(string what)
        {
            switch (what)
            {
                case "bold":
                case "italic":
                    Style(what == "bold");
                    break;
                case "respace":
                    Alter("Dàn lại chữ", delegate(LineChange c) { c.Respace = true; });
                    Settle();
                    ShowSelectionText();
                    break;
                case "front":
                    Alter("Đưa lên trên", delegate(LineChange c) { c.ToFront = true; });
                    Settle();
                    ShowSelectionText();
                    break;
                case "extra":
                    Alter("Vẽ lại ký tự bị mất", delegate(LineChange c) { c.Text = chosen[0].Line.Text; });
                    Settle();
                    ShowSelectionText();
                    break;
                case "brush":
                    StartBrush();
                    break;
                case "delete":
                    Delete();
                    break;
                case "picture":
                    ReplacePicture();
                    break;
                case "everywhere":
                    Settle();
                    if (origin != null) RunEverywhere(origin, total, Page);
                    break;
            }
        }

        /// <summary>Brings the text box up to date after a button changed the line.</summary>
        private void ShowSelectionText()
        {
            if (line.Visible && chosen.Count == 1 && chosen[0].Line != null) ShowLineBox(chosen[0].Line.Text.Length);
        }

        private void Delete()
        {
            Guard(delegate
            {
                if (writing != null && writing.Over == null)
                {
                    Escape();
                    return;
                }
                if (chosen.Count == 0) return;
                if (Locked)
                {
                    TellLocked();
                    return;
                }
                if (writing != null)
                {
                    // On a scan the words are part of the picture.
                    Writing w = writing;
                    session.Drop();
                    session.Do(model, "Xoá chữ trên ảnh quét", delegate(PageEditor e) { CoverScan(e, w); });
                    Deselect();
                    SetHover(null, -1);
                    canvas.Reload();
                    return;
                }
                Settle();
                if (chosen.Count == 0) return;
                List<Layer> gone = chosen;
                Layer first = chosen.Count == 1 ? chosen[0] : null;
                int page = Page;
                session.Do(model, gone.Count > 1 ? "Xoá " + gone.Count + " mục" : gone[0].Line != null ? "Xoá chữ" : IsPicture(gone[0]) ? "Xoá ảnh" : "Xoá lớp phủ", delegate(PageEditor e)
                {
                    foreach (Layer l in gone)
                        if (l.Line != null) e.DeleteLine(l.Line);
                        else e.DeleteShape(l.Shape);
                });
                Deselect();
                SetHover(null, -1);
                canvas.Reload();
                if (first != null) OfferEverywhere(first, null, page, "Xoá");
            });
        }

        private bool Nudge(Keys k, double points)
        {
            if (chosen.Count == 0 || writing != null) return false;
            Guard(delegate
            {
                double dx = k == Keys.Left ? -points : k == Keys.Right ? points : 0, dy = k == Keys.Up ? -points : k == Keys.Down ? points : 0;
                Matrix inv;
                if (!model.Page.ToDisplay.TryInvert(out inv)) return;
                PointD by = inv.ApplyVector(dx, dy);
                Alter("Di chuyển", delegate(LineChange c) { c.Move = c.Move * Matrix.Translate(by.X, by.Y); });
                calm.Stop();
                calm.Start();
            });
            return true;
        }

        // ---------------------------------------------------------------- the same on other pages

        private static bool Fits(Layer like, PageModel m, List<Layer> found)
        {
            HashSet<TextLine> twins = new HashSet<TextLine>();
            if (like.Line != null)
            {
                string text = like.Line.Text.Trim();
                foreach (TextLine l in m.Lines)
                {
                    if (l.Hidden || l.Text.Trim() != text || twins.Contains(l) || Math.Abs(l.Angle - like.Line.Angle) > 1) continue;
                    foreach (TextLine t in l.Twins) twins.Add(t);
                    found.Add(new Layer(l));
                }
            }
            else
                foreach (ShapeItem s in m.Shapes)
                    if (!s.Hidden && s.Repeats(like.Shape)) found.Add(new Layer(s));
            return found.Count > 0;
        }

        /// <summary>When a neighbouring page has the same thing, it is probably on every page: suggests to change it there too.</summary>
        private void OfferEverywhere(Layer like, LineChange how, int page, string verb)
        {
            EditSession s = session;
            object mine = offer = new object();
            if (s.PageCount < 2 || (like.Line != null && like.Line.Text.Trim().Length < 2)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int found = -1;
                try
                {
                    foreach (int p in new[] { page + 1, page - 1 })
                        if (found < 0 && p >= 0 && p < s.PageCount && Fits(like, s.Model(p), new List<Layer>())) found = p;
                }
                catch (Exception)
                {
                    // Only a suggestion.
                }
                if (found < 0 || IsDisposed) return;
                BeginInvoke((Action)delegate
                {
                    if (offer != mine || session != s || brushLine != null) return;
                    notice.Tell(Mood.Info, "Trang " + (found + 1) + " cũng có " + (like.Line != null ? "dòng chữ này" : "hình này") + ".", verb + " ở mọi trang", delegate
                    {
                        Guard(delegate
                        {
                            Settle();
                            // What was done to it since then belongs to it as well.
                            RunEverywhere(like, how != null && origin == like ? total : how, page);
                        });
                    }, null, null);
                });
            });
        }

        /// <param name="how">Null deletes.</param>
        private void RunEverywhere(Layer like, LineChange how, int done)
        {
            Settle();
            Deselect();
            notice.Clear();
            int items = 0;
            List<string> notes = new List<string>();
            int pages = Wait.Run(this, "Đang tìm và sửa trên " + session.PageCount + " trang…", delegate(Func<double, bool> report)
            {
                return session.Everywhere(how == null ? "Xoá ở mọi trang" : "Sửa ở mọi trang", delegate(int page, PageModel m, PageEditor e)
                {
                    List<Layer> found = new List<Layer>();
                    if (!Fits(like, m, found)) return false;
                    foreach (Layer l in found)
                    {
                        if (how == null && l.Line != null) e.DeleteLine(l.Line);
                        else if (how == null) e.DeleteShape(l.Shape);
                        else if (l.Line != null) e.ChangeLine(l.Line, how);
                        else e.ChangeShape(l.Shape, how);
                    }
                    items += found.Count;
                    return true;
                }, delegate(int page) { return report(page / (double)session.PageCount); }, notes);
            });
            canvas.Focus();
            canvas.Reload();
            if (pages < 0) notice.Tell(Mood.Info, "Đã dừng, chưa có trang nào thay đổi.");
            else if (pages == 0) notice.Tell(Mood.Info, "Không trang nào khác có nội dung giống như vậy.");
            else notice.Tell(notes.Count > 0 ? Mood.Warn : Mood.Info, "Đã sửa thêm " + items + " chỗ trên " + pages + " trang." + (notes.Count > 0 ? " " + Said(notes) : ""));
            UpdateBar();
        }

        // ---------------------------------------------------------------- taking over the look of another line

        private void StartBrush()
        {
            Settle();
            if (chosen.Count != 1 || chosen[0].Line == null) return;
            PageModel m = model;
            TextLine l = chosen[0].Line;
            Deselect();
            brushModel = m;
            brushLine = l;
            canvas.Cursor = Cursors.Cross;
            notice.Tell(Mood.Info, "Bấm vào từng dòng cần áp định dạng của “" + Short(l.Text) + "”, hoặc kéo để áp cho nhiều dòng. Esc để dừng.", "Xong", delegate { EndBrush(); }, null, null);
        }

        private void EndBrush()
        {
            if (brushLine == null) return;
            brushLine = null;
            brushModel = null;
            canvas.Cursor = Cursors.Default;
            canvas.Invalidate();
        }

        private void CopyFormat(PageModel m, List<Layer> on)
        {
            on = on.FindAll(delegate(Layer l) { return l.Line != null; });
            if (on.Count == 0) return;
            if (Locked)
            {
                TellLocked();
                return;
            }
            EditResult r = session.Do(m, "Chép định dạng", delegate(PageEditor e)
            {
                foreach (Layer l in on)
                {
                    LineChange c = new LineChange();
                    c.TakeFormat(m, l.Line, brushModel, brushLine);
                    e.ChangeLine(l.Line, c);
                }
            });
            canvas.Reload();
            if (r.Notes.Count > 0) notice.Tell(Mood.Warn, Said(r.Notes) + " Bấm tiếp dòng khác, hoặc Esc để dừng.", "Xong", delegate { EndBrush(); }, null, null);
        }

        private static string Short(string s)
        {
            s = s.Trim();
            return s.Length > 40 ? s.Substring(0, 38) + "…" : s;
        }

        // ---------------------------------------------------------------- fonts, size, angle

        private void Style(bool bold)
        {
            Guard(delegate
            {
                if (writing != null)
                {
                    Rewrite(delegate
                    {
                        if (bold) writing.Bold = !writing.Bold;
                        else writing.Italic = !writing.Italic;
                        SetFace();
                    });
                    ShowSelection();
                    return;
                }
                Settle();
                if (chosen.Count != 1 || chosen[0].Line == null) return;
                TextLine l = chosen[0].Line;
                bool b = bold ? !l.Font.Bold : l.Font.Bold, i = bold ? l.Font.Italic : !l.Font.Italic;
                DocFont own = model.Variant(l.Font, b, i, l.Text);
                FontFace face = own != null ? null : session.Fonts.FindVariant(l.Font, b, i, l.Text);
                Alter(bold ? "Chữ đậm" : "Chữ nghiêng", delegate(LineChange c)
                {
                    c.Own = own;
                    c.Font = face;
                });
                Settle();
            });
        }

        private void PickFont(FontChoice c)
        {
            if (writing != null)
            {
                Rewrite(delegate
                {
                    writing.Family = c.Family ?? writing.Family;
                    SetFace();
                });
                Refocus();
                return;
            }
            if (chosen.Count != 1 || chosen[0].Line == null) return;
            Settle();
            TextLine l = chosen[0].Line;
            if (c.Own != null && c.Own.Font == l.Font) return;
            FontFace face = c.Own != null ? null : session.Fonts.Find(c.Family, l.Font.Bold, l.Font.Italic);
            Alter("Đổi font", delegate(LineChange x)
            {
                x.Own = c.Own;
                x.Font = face;
            });
            Settle();
            Refocus();
        }

        private void SetSize(double v)
        {
            if (writing != null) Rewrite(delegate { writing.Size = v; });
            else if (chosen.Count == 1 && chosen[0].Line != null)
            {
                bool other = kind.Length > 0 && kind != "Đổi cỡ chữ";
                Alter("Đổi cỡ chữ", delegate(LineChange c) { c.Scale = v / chosen[0].Line.Size; });
                if (other) side.SizeBox.Value = v;
            }
        }

        private void SetAngle(double v)
        {
            if (writing != null)
            {
                Rewrite(delegate { writing.Angle = v + model.Page.Rotate; });
                return;
            }
            if (chosen.Count != 1) return;
            if (kind.Length > 0 && kind != "Xoay")
            {
                Settle();
                side.AngleBox.Value = v;
            }
            if (chosen.Count != 1) return;
            double was = ShownAngle(chosen[0]);
            PointD c = chosen[0].Box.Center;
            Alter("Xoay", delegate(LineChange x) { x.Move = Matrix.RotateAt(v - was, c); });
        }

        /// <summary>Angle as the reader sees it, counter-clockwise from upright.</summary>
        private double ShownAngle(Layer l)
        {
            double a = l.Line != null ? l.Line.Angle - model.Page.Rotate : l.Shape.AngleOn(model.Page.Rotate, IsPicture(l) ? session.Pictures.Of(l.Shape) : null);
            a = Math.Round(a, 2) % 360;
            return a > 180 ? a - 360 : a <= -180 ? a + 360 : a;
        }

        // ---------------------------------------------------------------- the panel

        private void ShowSelection()
        {
            const SidePanel.Parts Text = SidePanel.Parts.Font | SidePanel.Parts.Color | SidePanel.Parts.Alpha | SidePanel.Parts.Angle;
            if (session == null)
            {
                side.Help = "Mở một file PDF, hoặc kéo file thả vào cửa sổ này.\n\n" + HowTo;
                side.Show("Sửa chữ trong PDF", "", SidePanel.Parts.Help);
                return;
            }
            if (writing != null)
            {
                FillFonts();
                side.BoldButton.On = writing.Bold;
                side.ItalicButton.On = writing.Italic;
                side.SizeBox.Value = writing.Size;
                side.Ink.Value = writing.Color;
                side.SetAlpha(writing.Alpha);
                side.AngleBox.Value = Math.Round(writing.Angle - model.Page.Rotate, 2);
                side.Layers.Fill(layers, chosen.Count == 1 ? chosen[0] : null);
                if (writing.Over == null) side.Show("Thêm chữ", "Gõ vào khung trên trang. Ctrl+Enter để xong.", Text);
                else side.Show("Chữ trên ảnh quét", "Trang này là ảnh chụp, chữ nhìn thấy nằm trong ảnh. Khi sửa, chỗ cũ được che bằng màu nền và chữ mới viết đè lên.", Text | SidePanel.Parts.Remove | SidePanel.Parts.Layers);
                return;
            }
            if (chosen.Count == 0)
            {
                side.Help = HowTo;
                side.Show(Locked ? "File bị khoá sửa" : "Bấm vào chữ để sửa", "", SidePanel.Parts.Help);
                return;
            }
            Layer l = chosen[0];
            side.Layers.Fill(layers, l);
            SidePanel.Parts common = SidePanel.Parts.Remove | (layers.Count > 1 ? SidePanel.Parts.Layers : 0);
            if (chosen.Count > 1)
            {
                bool lines = chosen.Exists(delegate(Layer x) { return x.Line != null; });
                if (lines) side.Ink.Value = Theme.ToRgb(Theme.FromRgb(chosen.Find(delegate(Layer x) { return x.Line != null; }).Line.Color.Argb));
                side.SetAlpha(1);
                side.Show("Đã chọn " + chosen.Count + " mục", "Kéo để di chuyển cả nhóm, Delete để xoá.", SidePanel.Parts.Remove | (lines ? SidePanel.Parts.Color | SidePanel.Parts.Alpha : 0));
                return;
            }
            if (session.PageCount > 1 && total != null && !total.IsEmpty) common |= SidePanel.Parts.Everywhere;
            if (l.Line != null)
            {
                ShowLine(l, common | Text);
                return;
            }
            ShapeItem s = l.Shape;
            side.SetAlpha(s.State == null ? 1 : s.State.FillAlpha * s.State.GroupAlpha);
            side.AngleBox.Value = ShownAngle(l);
            bool path = s.Kind == ShapeKind.Path, picture = IsPicture(l);
            if (picture) common |= ShowPicture(s);
            if (path) side.Ink.Value = (s.Fill ? s.State.Fill : s.State.Stroke).Argb & 0xFFFFFF;
            RectD page = model.Page.Box;
            bool scan = picture && s.Body.Width * s.Body.Height > 0.7 * page.Width * page.Height && !model.Lines.Exists(delegate(TextLine x) { return !x.Hidden; });
            side.Show(LayerList.NameOf(l), scan ? "Cả trang này là một tấm ảnh nên không có chữ để sửa trực tiếp. Dùng “Che vùng” quanh chữ cũ, rồi bấm “Viết chữ”."
                : About(l.Box),
                common | (path ? SidePanel.Parts.Color : 0) | (s.Kind == ShapeKind.Annotation ? 0 : SidePanel.Parts.Alpha | SidePanel.Parts.Angle));
        }

        /// <summary>What to say about something chosen that is not text.</summary>
        private string About(Quad box)
        {
            string size = Math.Round((box.P1 - box.P0).Length) + " × " + Math.Round((box.P3 - box.P0).Length) + " pt. ";
            return size + (IsPicture(chosen[0]) ? "Kéo cạnh hoặc góc để co giãn, giữ Shift để giữ nguyên tỉ lệ." : "Xoá hoặc kéo ra chỗ khác để lộ chữ bên dưới.");
        }

        private void ShowLine(Layer l, SidePanel.Parts parts)
        {
            TextLine t = l.Line;
            FillFonts();
            side.BoldButton.On = t.Font.Bold;
            side.ItalicButton.On = t.Font.Italic;
            side.SizeBox.Value = Math.Round(t.Size, 2);
            side.Ink.Value = t.Color.Argb & 0xFFFFFF;
            side.SetAlpha(t.First.State.FillAlpha * t.First.State.GroupAlpha);
            side.AngleBox.Value = ShownAngle(l);
            side.Keep.Chosen = (int)keep;
            side.FitWidth.On = fitWidth2;
            parts |= SidePanel.Parts.Keep | SidePanel.Parts.LineTools;
            bool under = l.Covered || t.Covered;
            if (under) parts |= SidePanel.Parts.Front;
            if (t.Broken.Length > 0)
            {
                parts |= SidePanel.Parts.Extra;
                side.Extra.Text = "Vẽ lại ký tự bị mất: " + t.Broken;
            }
            side.Show("Dòng chữ", under ? "Đang nằm dưới lớp phủ. Sửa xong vẫn nằm dưới, trừ khi bấm “Đưa lên trên”." : "", parts);
        }

        /// <summary>The list was filled while the fonts of this computer were still being read.</summary>
        private bool shortList;

        private void FillFonts()
        {
            shortList = !session.Fonts.IsReady;
            List<FontChoice> list = new List<FontChoice>();
            string note = "";
            if (writing != null) list.Add(new FontChoice { Name = writing.Family, Family = writing.Family, Note = "đang dùng" });
            else
            {
                TextLine t = chosen[0].Line;
                list.Add(new FontChoice { Name = t.Font.Name, Own = model.FontOf(t.First), Note = "đang dùng" });
                foreach (DocFont f in model.UsedFonts())
                    if (f.Font != t.Font && f.Font.Name.Length > 0 && !list.Exists(delegate(FontChoice x) { return x.Name == f.Font.Name; })) list.Add(new FontChoice { Name = f.Font.Name, Own = f, Note = "trong file" });
                note = shortList ? "Đang đọc danh sách font của máy…" : AboutFont(t.Font);
            }
            if (!shortList)
                foreach (string f in session.Fonts.Families) list.Add(new FontChoice { Name = f, Family = f });
            side.SetFonts(list, note);
        }

        private string AboutFont(PdfFont font)
        {
            FontFace same = session.Fonts.FindSame(font), near = same == null ? session.Fonts.FindSimilar(font, "a") : null;
            return same != null && FontLibrary.IsCalled(same, font) ? "Máy có font này, gõ thêm chữ gì cũng khớp."
                : same != null ? "Máy không có font này nhưng có " + same + " cùng khuôn. Chữ nào trong file chưa có hình sẽ lấy từ đó."
                : near == null ? "" : "Máy không có font này. Chữ nào trong file chưa có hình sẽ mượn " + near + ".";
        }

        /// <summary>Completes a list that was filled too early.</summary>
        private void FontsKnown()
        {
            if (!shortList || session == null || (writing == null && (chosen.Count != 1 || chosen[0].Line == null))) return;
            FillFonts();
        }

        private const string HowTo =
            "• Bấm vào chữ rồi gõ. Chữ nghiêng, chữ chéo cũng sửa như vậy.\n\n" +
            "• Bấm thêm lần nữa vào cùng chỗ để chọn lớp nằm bên dưới.\n\n" +
            "• Kéo để di chuyển. Kéo góc hoặc cạnh để đổi cỡ, giữ Shift để giữ nguyên tỉ lệ. Kéo nút tròn để xoay.\n\n" +
            "• Bấm vào ảnh để thay ảnh khác hoặc xoay góc màu.\n\n" +
            "• “Nhìn xuyên” làm mờ lớp phủ, chữ bị che hiện màu cam.\n\n" +
            "• Kéo trên chỗ trống để chọn nhiều dòng. Giữ Ctrl khi bấm để chọn thêm.\n\n" +
            "• Dòng bị phần mềm khác làm xô lệch hoặc đổi font: chọn một dòng còn đúng, bấm “Chép định dạng”, rồi bấm vào dòng hỏng.";
    }
}
