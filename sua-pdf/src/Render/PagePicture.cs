using System;
using System.Drawing;

namespace SuaPdf.Render
{
    /// <summary>One page ready to be drawn at any size: as it is, or faded with all of its text on top.</summary>
    public sealed class PagePicture : IDisposable
    {
        private readonly PdfiumDocument page, text;

        /// <param name="textFile">Only the text of the page, to see through everything that lies over it; null for the normal look.</param>
        public PagePicture(byte[] pageFile, byte[] textFile)
        {
            page = new PdfiumDocument(pageFile);
            if (textFile != null) text = new PdfiumDocument(textFile);
        }

        /// <summary>Draws the rectangle <paramref name="part"/> of a page that measures <paramref name="full"/> pixels.</summary>
        public Bitmap Draw(Size full, Rectangle part)
        {
            Bitmap b = page.Draw(0, full, part, false);
            if (text == null) return b;
            using (Graphics g = Graphics.FromImage(b))
            using (Brush veil = new SolidBrush(Color.FromArgb(185, 255, 255, 255)))
            using (Bitmap t = text.Draw(0, full, part, true))
            {
                Rectangle all = new Rectangle(0, 0, b.Width, b.Height);
                g.FillRectangle(veil, all);
                g.DrawImage(t, all, all, GraphicsUnit.Pixel);
            }
            return b;
        }

        public void Dispose()
        {
            page.Dispose();
            if (text != null) text.Dispose();
        }
    }
}
