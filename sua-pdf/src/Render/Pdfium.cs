using System;
using System.Runtime.InteropServices;

namespace SuaPdf.Render
{
    /// <summary>
    /// The handful of PDFium functions needed to draw a page. PDFium is not thread safe, so every
    /// call happens while holding <see cref="Lock"/>.
    /// </summary>
    internal static class Pdfium
    {
        private const string Dll = "pdfium";
        public static readonly object Lock = new object();
        private static bool ready;

        public const int Bgrx = 3, Bgra = 4;
        public const int DrawAnnotations = 1;

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        private static extern void FPDF_InitLibrary();

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, IntPtr password);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern void FPDF_CloseDocument(IntPtr doc);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int FPDF_GetPageCount(IntPtr doc);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern uint FPDF_GetLastError();

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern void FPDF_ClosePage(IntPtr page);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern double FPDF_GetPageWidth(IntPtr page);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern double FPDF_GetPageHeight(IntPtr page);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr scan0, int stride);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern void FPDFBitmap_Destroy(IntPtr bitmap);

        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
        public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);

        public static void Init()
        {
            lock (Lock)
            {
                if (ready) return;
                FPDF_InitLibrary();
                ready = true;
            }
        }
    }
}
