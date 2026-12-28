using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SuaPdf.Core
{
    /// <summary>
    /// An open file together with its page models, undo history and the edit in progress. The window and
    /// the drawing thread share it; every member takes the lock itself.
    /// </summary>
    public sealed class EditSession
    {
        private sealed class Step
        {
            public string Label;
            public ChangeSet Changes;
            public int[] Pages;

            /// <summary>See <see cref="EditResult.Taken"/>.</summary>
            public List<KeyValuePair<string, int>> Taken;
        }

        private const int KeptModels = 8;

        private readonly object sync = new object();
        private readonly string password;
        private readonly FontLibrary fonts;
        private readonly EmbeddedFonts embedded;
        private readonly PageModel[] models;
        private readonly int[] versions;
        private readonly List<int> recent = new List<int>();
        private readonly List<Step> steps = new List<Step>();
        private int position, saved, stamp;
        private EditResult pending;
        private int pendingPage = -1;
        private PageModel before;

        public readonly PdfDocument Doc;
        public readonly Pictures Pictures;

        /// <summary>File the document came from or was last saved to.</summary>
        public string Path { get; private set; }

        public EditSession(string path, byte[] data, string password, FontLibrary fonts)
        {
            Doc = PdfDocument.Load(data, password);
            Path = path;
            this.password = password;
            this.fonts = fonts;
            embedded = new EmbeddedFonts(Doc);
            Pictures = new Pictures(Doc);
            models = new PageModel[Doc.Pages.Count];
            versions = new int[Doc.Pages.Count];
        }

        public int PageCount { get { return models.Length; } }
        public FontLibrary Fonts { get { return fonts; } }

        // ---------------------------------------------------------------- pages

        /// <summary>Contents of a page as it is shown now, the edit in progress included.</summary>
        public PageModel Model(int page)
        {
            lock (sync)
            {
                PageModel m = models[page];
                if (m == null)
                {
                    models[page] = m = Parse(page);
                    recent.Remove(page);
                    recent.Add(page);
                    if (recent.Count > KeptModels)
                    {
                        models[recent[0]] = null;
                        recent.RemoveAt(0);
                    }
                }
                return m;
            }
        }

        /// <summary>Lets go of what can be worked out again, for as long as nobody looks at the document.</summary>
        public void Rest()
        {
            lock (sync)
            {
                Array.Clear(models, 0, models.Length);
                recent.Clear();
            }
        }

        private PageModel Parse(int page)
        {
            PageModel m = PageParser.Parse(Doc, Doc.Pages[page]);
            m.Version = versions[page];
            return m;
        }

        /// <summary>The model when it is there already; null rather than making the caller wait.</summary>
        public PageModel ModelIfReady(int page)
        {
            if (!Monitor.TryEnter(sync)) return null;
            try
            {
                return models[page];
            }
            finally
            {
                Monitor.Exit(sync);
            }
        }

        /// <summary>Changes whenever the page looks different.</summary>
        public int Version(int page) { return Volatile.Read(ref versions[page]); }

        /// <summary>The page as a small file of its own, for the renderer.</summary>
        public byte[] PageFile(int page, out int version)
        {
            lock (sync)
            {
                version = versions[page];
                return PdfWriter.BuildPage(Doc, Doc.Pages[page]);
            }
        }

        /// <summary>Only the text of the page; see <see cref="PageEditor.TextOnly"/>.</summary>
        public byte[] TextFile(int page, int covered, int invisible, out int version)
        {
            lock (sync)
            {
                version = versions[page];
                return PageEditor.TextOnly(Model(page), covered, invisible);
            }
        }

        private void Touch(params int[] pages)
        {
            foreach (int p in pages)
            {
                models[p] = null;
                Volatile.Write(ref versions[p], ++stamp);
            }
        }

        // ---------------------------------------------------------------- editing

        public bool IsDirty { get { lock (sync) return pending != null || position != saved; } }
        public bool HasPending { get { lock (sync) return pending != null; } }

        /// <summary>
        /// Shows an edit without making it final. The next call starts again from the page without it, so
        /// <paramref name="m"/>, whose lines and shapes the editor gets, is the model as it was before.
        /// </summary>
        public EditResult Preview(PageModel m, Action<PageEditor> edit)
        {
            lock (sync)
            {
                Drop();
                int page = m.Page.Index;
                if (m.Version != versions[page]) throw new InvalidOperationException("Trang đã thay đổi, hãy chọn lại.");
                PageEditor e = new PageEditor(m, fonts, embedded, Pictures);
                edit(e);
                EditResult r = e.Apply();
                if (r.Changes.IsEmpty) return r;
                Touch(page);
                pending = r;
                pendingPage = page;
                before = m;
                return r;
            }
        }

        /// <summary>Makes the edit in progress final.</summary>
        public void Keep(string label)
        {
            lock (sync)
            {
                if (pending == null) return;
                Push(label, pending.Changes, new[] { pendingPage }, pending.Taken);
                pending = null;
                before = null;
            }
        }

        /// <summary>Takes the edit in progress back.</summary>
        public void Drop()
        {
            lock (sync)
            {
                if (pending == null) return;
                Doc.Undo(pending.Changes);
                Touch(pendingPage);
                models[pendingPage] = before;
                before.Version = versions[pendingPage];
                pending = null;
                before = null;
            }
        }

        public EditResult Do(PageModel m, string label, Action<PageEditor> edit)
        {
            lock (sync)
            {
                EditResult r = Preview(m, edit);
                Keep(label);
                return r;
            }
        }

        /// <summary>
        /// Repeats an edit on every page where the callback finds something to do, as one step. Returns the
        /// number of pages changed, or -1 when <paramref name="proceed"/> asked to stop.
        /// </summary>
        public int Everywhere(string label, Func<int, PageModel, PageEditor, bool> edit, Func<int, bool> proceed, List<string> notes)
        {
            lock (sync)
            {
                List<int> pages = new List<int>();
                List<KeyValuePair<string, int>> taken = new List<KeyValuePair<string, int>>();
                ChangeSet all;
                Doc.Begin();
                try
                {
                    for (int i = 0; i < models.Length; i++)
                    {
                        if (!proceed(i))
                        {
                            Doc.Rollback();
                            return -1;
                        }
                        PageModel m = models[i] ?? Parse(i);
                        PageEditor e = new PageEditor(m, fonts, embedded, Pictures);
                        if (!edit(i, m, e)) continue;
                        EditResult r = e.Apply();
                        foreach (string n in r.Notes)
                            if (!notes.Contains(n)) notes.Add(n);
                        taken.AddRange(r.Taken);
                        pages.Add(i);
                    }
                    all = Doc.Commit();
                }
                catch
                {
                    Doc.Rollback();
                    throw;
                }
                if (pages.Count == 0) return 0;
                Touch(pages.ToArray());
                Push(label, all, pages.ToArray(), taken);
                return pages.Count;
            }
        }

        private void Push(string label, ChangeSet changes, int[] pages, List<KeyValuePair<string, int>> taken)
        {
            steps.RemoveRange(position, steps.Count - position);
            if (saved > position) saved = -1;
            steps.Add(new Step { Label = label, Changes = changes, Pages = pages, Taken = taken });
            position++;
        }

        /// <summary>What Undo and Redo would do, null when there is nothing.</summary>
        public string UndoLabel { get { lock (sync) return position > 0 ? steps[position - 1].Label : null; } }
        public string RedoLabel { get { lock (sync) return position < steps.Count ? steps[position].Label : null; } }

        /// <summary>Takes back the last step and returns the pages it had changed; null when there was none.</summary>
        public int[] Undo()
        {
            lock (sync)
            {
                Drop();
                if (position == 0) return null;
                Step s = steps[--position];
                Doc.Undo(s.Changes);
                Touch(s.Pages);
                return s.Pages;
            }
        }

        public int[] Redo()
        {
            lock (sync)
            {
                Drop();
                if (position == steps.Count) return null;
                Step s = steps[position++];
                Doc.Redo(s.Changes);
                Touch(s.Pages);
                return s.Pages;
            }
        }

        // ---------------------------------------------------------------- saving

        /// <summary>
        /// Writes the document next to its destination, reads it back to be sure that it is sound, and only
        /// then puts it in place of the old file.
        /// </summary>
        public void Save(string path)
        {
            lock (sync)
            {
                Keep("Sửa chữ");
                path = System.IO.Path.GetFullPath(path);
                HashSet<KeyValuePair<string, int>> taken = new HashSet<KeyValuePair<string, int>>();
                for (int i = 0; i < position; i++) taken.UnionWith(steps[i].Taken);
                string temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), "~suapdf" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                try
                {
                    using (FileStream s = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        PdfWriter.Save(Doc, s, taken);
                        s.Flush(true);
                    }
                    Verify(temp);
                    Replace(temp, path);
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                Path = path;
                saved = position;
            }
        }

        private void Verify(string file)
        {
            const string Broken = "File vừa ghi đọc lại không đúng nên đã bị huỷ. File cũ vẫn còn nguyên.";
            PdfDocument d;
            try
            {
                d = PdfDocument.Load(File.ReadAllBytes(file), password);
            }
            catch (PdfException e)
            {
                throw new PdfException(Broken + "\n" + e.Message);
            }
            if (d.WasRepaired || d.Pages.Count != Doc.Pages.Count) throw new PdfException(Broken);
            HashSet<int> pages = new HashSet<int>();
            for (int i = 0; i < position; i++)
                foreach (int p in steps[i].Pages) pages.Add(p);
            int left = 20;
            foreach (int p in pages)
            {
                if (left-- == 0) break;
                PageModel a = models[p] ?? Parse(p), b = PageParser.Parse(d, d.Pages[p]);
                bool same = a.Texts.Count == b.Texts.Count && a.Shapes.Count == b.Shapes.Count && a.Lines.Count == b.Lines.Count;
                for (int i = 0; same && i < a.Lines.Count; i++) same = Readable(a.Lines[i].Text) == Readable(b.Lines[i].Text);
                if (!same) throw new PdfException(Broken);
            }
        }

        /// <summary>The text with all glyphs of unknown meaning alike.</summary>
        private static string Readable(string s)
        {
            char[] c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
                if (PdfFont.IsPlaceholder(c[i])) c[i] = '\uE000';
            return new string(c);
        }

        private static void Replace(string temp, string path)
        {
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }
            try
            {
                // Keeps the permissions and attributes of the old file.
                File.Replace(temp, path, null, true);
            }
            catch (IOException)
            {
                // Some network and cloud folders cannot swap files.
                File.Copy(temp, path, true);
            }
            catch (PlatformNotSupportedException)
            {
                File.Copy(temp, path, true);
            }
        }
    }
}
