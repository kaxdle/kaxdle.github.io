# Drives the program with mouse and keyboard on a real Windows desktop and takes pictures of it.
# usage: powershell -File ui.ps1 -Exe SuaPDF.exe -Samples tests\samples -Out DIR -Tests Tests.exe
param([string]$Exe, [string]$Samples, [string]$Out, [string]$Tests)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing, System.Windows.Forms -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class Ui
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT M; [FieldOffset(0)] public KEYBDINPUT K; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint Type; public UNION U; }

    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, byte[] d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(byte[] d, int flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);

    delegate bool Visit(IntPtr h, IntPtr x);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Visit v, IntPtr x);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit v, IntPtr x);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);

    public static IntPtr Window;

    static string TextOf(IntPtr h)
    {
        StringBuilder s = new StringBuilder(500);
        GetWindowText(h, s, s.Capacity);
        return s.ToString();
    }

    /// <summary>Every visible part of every window of the program, with its place inside the main window.</summary>
    static List<KeyValuePair<string, Rectangle>> Parts()
    {
        List<KeyValuePair<string, Rectangle>> all = new List<KeyValuePair<string, Rectangle>>();
        uint own;
        GetWindowThreadProcessId(Window, out own);
        Point o = At(0, 0);
        Visit add = delegate(IntPtr h, IntPtr x)
        {
            RECT a;
            if (!IsWindowVisible(h)) return true;
            GetWindowRect(h, out a);
            all.Add(new KeyValuePair<string, Rectangle>(TextOf(h), new Rectangle(a.L - o.X, a.T - o.Y, a.R - a.L, a.B - a.T)));
            return true;
        };
        EnumWindows(delegate(IntPtr h, IntPtr x)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if (p == own && IsWindowVisible(h))
            {
                add(h, x);
                EnumChildWindows(h, add, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        return all;
    }

    public static string[] List()
    {
        List<string> l = new List<string>();
        foreach (KeyValuePair<string, Rectangle> p in Parts()) l.Add(p.Value.X + "," + p.Value.Y + " " + p.Value.Width + "x" + p.Value.Height + " " + p.Key);
        return l.ToArray();
    }

    /// <summary>Presses the button with these words on it.</summary>
    public static void Button(string text) { Button(text, -1, -1); }

    /// <summary>Clicks at a place inside the part with this name.</summary>
    public static void Button(string text, int x, int y)
    {
        foreach (KeyValuePair<string, Rectangle> p in Parts())
        {
            if (p.Key != text) continue;
            Click(p.Value.X + (x < 0 ? p.Value.Width / 2 : x), p.Value.Y + (y < 0 ? p.Value.Height / 2 : y));
            return;
        }
        throw new Exception("There is no button '" + text + "' now. There are: " + string.Join(" | ", List()));
    }

    /// <summary>The screens of test machines are small at first.</summary>
    public static string Screen(int w, int h)
    {
        SetProcessDPIAware();
        // DEVMODEW: size at 68, fields at 72, width at 172, height at 176.
        byte[] d = new byte[220];
        BitConverter.GetBytes((ushort)220).CopyTo(d, 68);
        EnumDisplaySettings(null, -1, d);
        string was = BitConverter.ToInt32(d, 172) + "x" + BitConverter.ToInt32(d, 176);
        BitConverter.GetBytes(0x180000).CopyTo(d, 72);
        BitConverter.GetBytes(w).CopyTo(d, 172);
        BitConverter.GetBytes(h).CopyTo(d, 176);
        int r = ChangeDisplaySettings(d, 0);
        return "screen was " + was + ", asked for " + w + "x" + h + ", result " + r;
    }

    public static string Arrange(IntPtr h, int w, int hh)
    {
        Window = h;
        RECT a, c;
        GetWindowRect(h, out a);
        GetClientRect(h, out c);
        SetWindowPos(h, new IntPtr(-1), 0, 0, w + (a.R - a.L) - c.R, hh + (a.B - a.T) - c.B, 0);
        SetForegroundWindow(h);
        Thread.Sleep(600);
        GetClientRect(h, out c);
        return c.R + "x" + c.B;
    }

    static Point At(int x, int y)
    {
        Point p = new Point(x, y);
        ClientToScreen(Window, ref p);
        return p;
    }

    static void Mouse(uint flags, int data)
    {
        INPUT i = new INPUT { Type = 0 };
        i.U.M = new MOUSEINPUT { Flags = flags, Data = unchecked((uint)data) };
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void Move(int x, int y)
    {
        Point p = At(x, y);
        SetCursorPos(p.X, p.Y);
        Mouse(1, 0);
        Thread.Sleep(150);
    }

    public static void Click(int x, int y)
    {
        Move(x, y);
        Mouse(2, 0);
        Thread.Sleep(40);
        Mouse(4, 0);
        Thread.Sleep(500);
    }

    public static void Drag(int x, int y, int tx, int ty)
    {
        Move(x, y);
        Mouse(2, 0);
        for (int i = 1; i <= 8; i++)
        {
            Move(x + (tx - x) * i / 8, y + (ty - y) * i / 8);
            Thread.Sleep(20);
        }
        Thread.Sleep(200);
        Mouse(4, 0);
        Thread.Sleep(500);
    }

    static void Key(ushort vk, ushort scan, uint flags)
    {
        INPUT i = new INPUT { Type = 1 };
        i.U.K = new KEYBDINPUT { Vk = vk, Scan = scan, Flags = flags };
        SendInput(1, new[] { i }, Marshal.SizeOf(typeof(INPUT)));
    }

    /// <summary>Types the way Vietnamese keyboard programs do: letter by letter as Unicode, taking letters back to add accents.</summary>
    public static void Type(string text)
    {
        foreach (char c in text)
        {
            string d = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
            if (d.Length > 1)
            {
                Unicode(d[0]);
                Key(8, 0, 0);
                Key(8, 0, 2);
            }
            Unicode(c);
            Thread.Sleep(8);
        }
        Thread.Sleep(500);
    }

    static void Unicode(char c)
    {
        Key(0, c, 4);
        Key(0, c, 6);
    }

    public static void Press(params int[] keys)
    {
        foreach (int k in keys) Key((ushort)k, 0, 0);
        for (int i = keys.Length - 1; i >= 0; i--) Key((ushort)keys[i], 0, 2);
        Thread.Sleep(400);
    }

    public static void Close() { PostMessage(Window, 0x10, IntPtr.Zero, IntPtr.Zero); Thread.Sleep(800); }

    public static void Shot(string file)
    {
        RECT a;
        GetWindowRect(Window, out a);
        using (Bitmap b = new Bitmap(a.R - a.L, a.B - a.T))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(a.L, a.T, 0, 0, b.Size);
            b.Save(file, ImageFormat.Png);
        }
    }
}
'@
New-Item -ItemType Directory -Force $Out | Out-Null
$CTRL = 0x11; $SHIFT = 0x10; $ALT = 0x12; $ENTER = 0x0D; $ESC = 0x1B; $END = 0x23; $RIGHT = 0x27; $TAB = 0x09
$script:n = 0; $script:p = $null; $script:file = ''; $script:failed = 0

function Start-App([string]$sample, [string]$as) {
    $script:file = ''
    if ($sample) { $script:file = Join-Path (Resolve-Path $Out).Path $as; Copy-Item (Join-Path $Samples $sample) $script:file -Force }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $script:p = if ($script:file) { Start-Process $Exe -ArgumentList "`"$($script:file)`"" -PassThru } else { Start-Process $Exe -PassThru }
    for ($i = 0; $i -lt 150 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
    $ready = $clock.ElapsedMilliseconds
    Start-Sleep -Milliseconds 1200
    $size = [Ui]::Arrange($p.MainWindowHandle, 1232, 783)
    $p.Refresh()
    "{0}: window after {1} ms, client {2}, title '{3}', {4:N0} MB" -f $as, $ready, $size, $p.MainWindowTitle, ($p.WorkingSet64 / 1MB)
}
function Shot([string]$name) {
    $script:n++
    [Ui]::Shot((Join-Path (Resolve-Path $Out).Path ('{0:00}-{1}.png' -f $script:n, $name)))
}
# The pictures as text, for whoever can only read the log.
function Write-Shots {
    Add-Type -AssemblyName System.Drawing
    '::group::Pictures'
    foreach ($f in Get-ChildItem $Out -Filter *.png) {
        $b = [Convert]::ToBase64String([IO.File]::ReadAllBytes($f.FullName))
        "PICTURE $($f.Name) $($b.Length)"
        for ($i = 0; $i -lt $b.Length; $i += 8000) { 'P64 ' + $b.Substring($i, [Math]::Min(8000, $b.Length - $i)) }
    }
    '::endgroup::'
}
function Save-App {
    [Ui]::Press($CTRL, 0x53)
    [Ui]::Button('Ghi đè')
    Start-Sleep -Milliseconds 700
}
function Stop-App {
    if ($p.HasExited) { throw "The program ended by itself with code $($p.ExitCode)" }
    [Ui]::Close()
    if (-not $p.WaitForExit(1500)) {
        Shot 'close-question'
        [Ui]::Button('Không lưu')
        if (-not $p.WaitForExit(4000)) { Shot 'does-not-close'; $p.Kill(); throw 'The program does not close' }
    }
    "ended with code $($p.ExitCode)"
}
# Looks for text in the saved file.
function Expect([string]$text) {
    $dump = & $Tests dump $script:file
    if ($dump -match [regex]::Escape($text)) { "  found in the saved file: $text" }
    else { $script:failed++; "  NOT FOUND in the saved file: $text"; $dump | Select-Object -First 60 }
}
function Try-Part([string]$name, [scriptblock]$what) {
    "---- $name"
    try { & $what }
    catch {
        $script:failed++
        "FAILED: $_"
        Shot "failed-$name"
        [Ui]::List() | Select-Object -First 60
        if ($p -and -not $p.HasExited) { $p.Kill() }
    }
}

[Console]::OutputEncoding = [Text.Encoding]::UTF8
[Ui]::Screen(1600, 1000)

Try-Part 'welcome' {
    Start-App '' 'welcome'
    Shot 'welcome'
    [Ui]::List()
    Stop-App
}
Try-Part 'contract' {
    Start-App 'hop-dong.pdf' 'sua-chu.pdf'
    Shot 'open'
    [Ui]::Click(320, 512)
    [Ui]::List()
    [Ui]::Press($END)
    [Ui]::Type(' và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt')
    Shot 'typed'
    [Ui]::Press($ENTER)
    [Ui]::Click(780, 676)
    [Ui]::Press($CTRL, 0x41)
    [Ui]::Type('12.345.600')
    [Ui]::Press($ENTER)
    Shot 'amount'
    [Ui]::Press($CTRL, 0x53)
    Shot 'overwrite-question'
    [Ui]::Button('Ghi đè')
    Start-Sleep -Milliseconds 700
    Shot 'saved'
    Stop-App
    Expect 'và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt'
    Expect '12.345.600'
}
Try-Part 'below overlay' {
    Start-App 'duoi-overlay.pdf' 'duoi-lop-phu.pdf'
    [Ui]::Click(250, 380)
    Shot 'overlay-picked'
    [Ui]::Click(250, 380)
    [Ui]::Press($CTRL, 0x41)
    [Ui]::Type('Đã sửa chữ dưới tấm ảnh')
    Shot 'below-overlay'
    [Ui]::Press($ENTER)
    [Ui]::Click(220, 655)
    [Ui]::Button('Màu')
    Shot 'colours'
    [Ui]::Button('Bảng màu', 40, 60)
    [Ui]::Button('Góc xoay', 30, 15)
    [Ui]::Press($CTRL, 0x41)
    [Ui]::Type('20')
    [Ui]::Press($ENTER)
    Shot 'coloured-and-turned'
    Save-App
    Stop-App
    Expect 'Đã sửa chữ dưới tấm ảnh'
}
Try-Part 'diagonal' {
    Start-App 'chu-cheo.pdf' 'chu-cheo.pdf'
    Shot 'diagonal-before'
    [Ui]::Click(755, 340)
    [Ui]::Press($CTRL, 0x41)
    [Ui]::Type('Chữ chéo đã sửa')
    Shot 'diagonal'
    [Ui]::Press($ENTER)
    Save-App
    Stop-App
    Expect 'Chữ chéo đã sửa'
}
Try-Part 'copy format' {
    Start-App 'hop-dong-hong.pdf' 'chep-dinh-dang.pdf'
    [Ui]::Click(343, 543)
    [Ui]::Button('Chép định dạng')
    [Ui]::Click(283, 578)
    Shot 'format-copied'
    [Ui]::Press($ESC)
    Save-App
    Stop-App
}
Write-Shots
"$script:failed problems"
exit [Math]::Min($script:failed, 1)
