using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using SuaPdf.Core;
using SuaPdf.Render;

namespace SuaPdf.UI
{
    /// <summary>A piece of a page at a certain size.</summary>
    internal struct View
    {
        public int Page, Version;

        /// <summary>Pixels of the whole page, and the rectangle of it that is meant.</summary>
        public Size Full;
        public Rectangle Part;
        public bool Through;

        public bool Same(View o) { return Page == o.Page && Version == o.Version && Full == o.Full && Part == o.Part && Through == o.Through; }
    }

    internal sealed class Shot : IDisposable
    {
        public View View;
        public Bitmap Image;
        public void Dispose() { Image.Dispose(); }
    }

    /// <summary>Draws pages on a thread of its own, so that the window stays responsive on heavy ones.</summary>
    internal sealed class Painter : IDisposable
    {
        private sealed class Kept
        {
            public int Page, Version;
            public bool Through;
            public PagePicture Picture;
        }

        private const int MostKept = 4;

        private readonly EditSession session;
        private readonly object gate = new object();
        private readonly List<Kept> kept = new List<Kept>();
        private List<View> wanted = new List<View>();
        private View busy = new View { Page = -1 };
        private bool stop;

        /// <summary>Both are raised on the drawing thread.</summary>
        public event Action<Shot> Done;
        public event Action<int, string> Failed;

        public Painter(EditSession session)
        {
            this.session = session;
            new Thread(Work, 4 << 20) { IsBackground = true, Name = "Painter" }.Start();
        }

        /// <summary>Replaces the list of things to draw, most urgent first.</summary>
        public void Want(List<View> views)
        {
            lock (gate)
            {
                wanted = views;
                views.RemoveAll(delegate(View v) { return v.Same(busy); });
                Monitor.Pulse(gate);
            }
        }

        private void Work()
        {
            while (true)
            {
                View v;
                lock (gate)
                {
                    busy.Page = -1;
                    while (wanted.Count == 0 && !stop) Monitor.Wait(gate);
                    if (stop) break;
                    v = wanted[0];
                    wanted.RemoveAt(0);
                    busy = v;
                }
                Shot s = null;
                try
                {
                    Kept k = Open(v.Page, v.Through);
                    v.Version = k.Version;
                    s = new Shot { View = v, Image = k.Picture.Draw(v.Full, v.Part) };
                }
                catch (Exception e)
                {
                    if (Failed != null) Failed(v.Page, e.Message);
                }
                if (s == null) continue;
                if (Done != null && !stop) Done(s);
                else s.Dispose();
            }
            foreach (Kept k in kept) k.Picture.Dispose();
        }

        private Kept Open(int page, bool through)
        {
            int version = session.Version(page);
            for (int i = 0; i < kept.Count; i++)
            {
                Kept k = kept[i];
                if (k.Page != page || k.Through != through) continue;
                kept.RemoveAt(i);
                if (k.Version == version)
                {
                    kept.Add(k);
                    return k;
                }
                k.Picture.Dispose();
                break;
            }
            while (kept.Count >= MostKept)
            {
                kept[0].Picture.Dispose();
                kept.RemoveAt(0);
            }
            Kept n = new Kept { Page = page, Through = through };
            byte[] file = session.PageFile(page, out n.Version), text = null;
            if (through) text = session.TextFile(page, Theme.ToRgb(Theme.Under), Theme.ToRgb(Theme.Accent), out n.Version);
            n.Picture = new PagePicture(file, text);
            kept.Add(n);
            return n;
        }

        public void Dispose()
        {
            lock (gate)
            {
                stop = true;
                Monitor.Pulse(gate);
            }
        }
    }
}
