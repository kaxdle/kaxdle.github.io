using System;
using System.Threading;
using System.Windows.Forms;
using SuaPdf.UI;

namespace SuaPdf
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (Relay.HandOver(args)) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { Report(e.Exception); };
            Application.Run(new MainForm(args));
        }

        /// <summary>The document is still in memory, so the user gets the chance to save it under another name.</summary>
        private static void Report(Exception e)
        {
            string where = e.StackTrace ?? "";
            if (where.Length > 700) where = where.Substring(0, 700) + "…";
            Ask.Tell(Form.ActiveForm, "Có lỗi ngoài dự kiến", "Nên lưu thành file mới rồi mở lại chương trình.\n\n" + e.GetType().Name + ": " + e.Message + "\n\n" + where);
        }
    }
}
