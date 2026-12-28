using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SuaPdf.Core;

namespace SuaPdf.Render
{
    /// <summary>A PDF opened in PDFium from memory, used for drawing only.</summary>
    public sealed class PdfiumDocument : IDisposable
    {
        private GCHandle pin;
        private IntPtr doc;

        public PdfiumDocument(byte[] data)
        {
            Pdfium.Init();
            pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            lock (Pdfium.Lock) doc = Pdfium.FPDF_LoadMemDocument(pin.AddrOfPinnedObject(), data.Length, IntPtr.Zero);
            if (doc != IntPtr.Zero) return;
            uint err;
            lock (Pdfium.Lock) err = Pdfium.FPDF_GetLastError();
            pin.Free();
            throw new PdfException("Không dựng được hình trang (mã PDFium " + err + ").");
        }

        public int PageCount
        {
            get { lock (Pdfium.Lock) return Pdfium.FPDF_GetPageCount(doc); }
        }

        /// <summary>
        /// Draws part of a page. The page is scaled to <paramref name="full"/> pixels and the bitmap
        /// receives the <paramref name="part"/> rectangle of it.
        /// </summary>
        public Bitmap Draw(int index, Size full, Rectangle part, bool transparent)
        {
            Bitmap bmp = new Bitmap(part.Width, part.Height, transparent ? PixelFormat.Format32bppArgb : PixelFormat.Format32bppRgb);
            BitmapData bits = bmp.LockBits(new Rectangle(0, 0, part.Width, part.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
            try
            {
                lock (Pdfium.Lock)
                {
                    IntPtr page = Pdfium.FPDF_LoadPage(doc, index);
                    IntPtr target = Pdfium.FPDFBitmap_CreateEx(part.Width, part.Height, transparent ? Pdfium.Bgra : Pdfium.Bgrx, bits.Scan0, bits.Stride);
                    try
                    {
                        Pdfium.FPDFBitmap_FillRect(target, 0, 0, part.Width, part.Height, transparent ? 0u : 0xFFFFFFFFu);
                        if (page != IntPtr.Zero) Pdfium.FPDF_RenderPageBitmap(target, page, -part.X, -part.Y, full.Width, full.Height, 0, Pdfium.DrawAnnotations);
                    }
                    finally
                    {
                        Pdfium.FPDFBitmap_Destroy(target);
                        if (page != IntPtr.Zero) Pdfium.FPDF_ClosePage(page);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bits);
            }
            return bmp;
        }

        public void Dispose()
        {
            if (doc == IntPtr.Zero) return;
            lock (Pdfium.Lock) Pdfium.FPDF_CloseDocument(doc);
            doc = IntPtr.Zero;
            pin.Free();
        }
    }
}
