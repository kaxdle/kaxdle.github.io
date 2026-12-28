using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SuaPdf.UI
{
    /// <summary>
    /// A file opened in Explorer goes to the window that is there already, as one more tab: the second copy of the program
    /// tells the first one its name and ends.
    /// </summary>
    internal static class Relay
    {
        private const int CopyData = 0x4A, Restore = 9, SkipIfHung = 2, Patience = 20000, MostText = 1 << 20;
        private const string Mark = "SuaPDF.TakesFiles";

        /// <summary>Tells our messages from those of other programs.</summary>
        private static readonly IntPtr Ours = new IntPtr(0x46445053);

        /// <summary>
        /// Held from looking for a window until there is one. When several files are opened at once, each of them starts a
        /// copy of the program, and only the first copy may find no window.
        /// </summary>
        private static Mutex turn;

        [StructLayout(LayoutKind.Sequential)]
        private struct Letter
        {
            public IntPtr Kind;
            public int Size;
            public IntPtr Text;
        }

        private delegate bool Visit(IntPtr window, IntPtr unused);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(Visit visit, IntPtr unused);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr window, string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr window, string name, IntPtr value);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr window, string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr from, ref Letter letter, int how, int milliseconds, out IntPtr answer);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int how);

        [DllImport("user32.dll")]
        private static extern IntPtr GetLastActivePopup(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        private static bool OnWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        /// <summary>True when a window that is open already takes the files, so that this copy of the program is not needed.</summary>
        public static bool HandOver(string[] files)
        {
            if (files.Length == 0 || !OnWindows) return false;
            try
            {
                Mutex m = new Mutex(false, "Local\\SuaPDF.Opening");
                try
                {
                    if (m.WaitOne(Patience)) turn = m;
                    else m.Close();
                }
                catch (AbandonedMutexException)
                {
                    // The copy that had it is gone, so it is ours now.
                    turn = m;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // It belongs to a copy that runs as administrator. That one would not take anything from us anyway.
            }
            catch (IOException)
            {
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            List<IntPtr> windows = new List<IntPtr>();
            EnumWindows(delegate(IntPtr w, IntPtr unused)
            {
                if (GetProp(w, Mark) != IntPtr.Zero) windows.Add(w);
                return true;
            }, IntPtr.Zero);
            foreach (IntPtr w in windows)
            {
                if (!Send(w, files)) continue;
                Release();
                // Whoever was started by the user may bring a window to the front; the window itself may not.
                if (IsIconic(w)) ShowWindowAsync(w, Restore);
                SetForegroundWindow(GetLastActivePopup(w));
                return true;
            }
            return false;
        }

        private static bool Send(IntPtr window, string[] files)
        {
            // The other copy may have been started in another folder.
            string text = string.Join("\n", Array.ConvertAll<string, string>(files, Whole));
            Letter l = new Letter { Kind = Ours, Size = 2 * text.Length, Text = Marshal.StringToHGlobalUni(text) };
            try
            {
                IntPtr answer;
                return SendMessageTimeout(window, CopyData, IntPtr.Zero, ref l, SkipIfHung, Patience, out answer) != IntPtr.Zero && answer != IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(l.Text);
            }
        }

        private static string Whole(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (ArgumentException)
            {
                return path;
            }
            catch (NotSupportedException)
            {
                return path;
            }
            catch (PathTooLongException)
            {
                return path;
            }
        }

        /// <summary>From now on this window takes files.</summary>
        public static void Ready(IntPtr window)
        {
            if (!OnWindows) return;
            SetProp(window, Mark, new IntPtr(1));
            Release();
        }

        public static void Gone(IntPtr window)
        {
            if (OnWindows) RemoveProp(window, Mark);
        }

        private static void Release()
        {
            if (turn == null) return;
            turn.ReleaseMutex();
            turn.Close();
            turn = null;
        }

        /// <summary>The files that another copy of the program sends; null when the message is about something else.</summary>
        public static string[] Read(ref Message m)
        {
            if (m.Msg != CopyData || m.LParam == IntPtr.Zero) return null;
            Letter l = (Letter)m.GetLParam(typeof(Letter));
            if (l.Kind != Ours || l.Text == IntPtr.Zero || l.Size <= 0 || l.Size > MostText) return null;
            return Marshal.PtrToStringUni(l.Text, l.Size / 2).Split('\n');
        }
    }
}
