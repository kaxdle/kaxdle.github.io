# Drives the program with mouse and keyboard on a real Windows desktop and takes pictures of it.
# usage: powershell -File ui.ps1 -Exe SuaPDF.exe -Samples tests\samples -Out DIR -Tests Tests.exe [-Other BUILT-BY-CSC.exe] [-Printed DIR]
param([string]$Exe, [string]$Samples, [string]$Out, [string]$Tests, [string]$Other, [string]$Printed)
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
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);

    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, int a, IntPtr b, uint how);
    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr h);

    delegate bool Visit(IntPtr h, IntPtr x);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Visit v, IntPtr x);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit v, IntPtr x);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, StringBuilder l);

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
    public static void Button(string text)
    {
        Rectangle r = Find(text);
        Reach(text, r.X + r.Width / 2, r.Y + r.Height / 2);
        Click(r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    /// <summary>Makes sure that a message that begins like this is there and can really be seen.</summary>
    public static string See(string start)
    {
        long ms;
        KeyValuePair<string, Rectangle> p = Wait(start, false, 3, out ms);
        Reach(p.Key, p.Value.X + 20, p.Value.Y + p.Value.Height / 2);
        return "  says: " + p.Key + (ms == 0 ? "" : " (" + ms + " ms late)");
    }

    /// <summary>The same for something that may take a while; tells how long it took.</summary>
    public static string Await(string start, int seconds)
    {
        long ms;
        KeyValuePair<string, Rectangle> p = Wait(start, false, seconds, out ms);
        return "  after " + ms + " ms: " + p.Key;
    }

    /// <summary>What came later than half a second after the click, as someone at the screen would notice.</summary>
    public static readonly List<string> Late = new List<string>();

    /// <summary>Finds a part of the window by its text. Gives the program some time, for a machine as busy as this one.</summary>
    static KeyValuePair<string, Rectangle> Wait(string text, bool whole, int seconds, out long ms)
    {
        System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
        for (ms = 0; ; ms = w.ElapsedMilliseconds)
        {
            foreach (KeyValuePair<string, Rectangle> p in Parts())
                if (whole ? p.Key == text : p.Key.StartsWith(text)) return p;
            if (ms > seconds * 1000) throw new Exception("There is no '" + text + "' within " + seconds + " s. There are: " + string.Join(" | ", List()));
            Thread.Sleep(10);
        }
    }

    /// <summary>Fails unless the font list shows a name that begins like this.</summary>
    public static string Font(string start)
    {
        string name = "";
        // Every letter that is typed shows the page with another font.
        for (int i = 0; i < 40; i++)
        {
            EnumChildWindows(Window, delegate(IntPtr h, IntPtr l)
            {
                StringBuilder s = new StringBuilder(200);
                GetClassName(h, s, s.Capacity);
                if (s.ToString().IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) < 0) return true;
                SendMessage(h, 0xD, (IntPtr)200, s);
                name = s.ToString();
                return false;
            }, IntPtr.Zero);
            if (name.StartsWith(start)) return "  font: " + name;
            Thread.Sleep(100);
        }
        throw new Exception("The font is '" + name + "' instead of '" + start + "'");
    }

    static void Reach(string text, int x, int y)
    {
        string there = TextOf(WindowFromPoint(At(x, y)));
        if (there != text) throw new Exception("'" + text + "' is not where it can be seen: at " + x + "," + y + " there is '" + there + "'");
    }

    /// <summary>Clicks this far from the upper left corner of the part with this name.</summary>
    public static void From(string text, int x, int y)
    {
        Rectangle r = Find(text);
        Click(r.X + x, r.Y + y);
    }

    /// <summary>Drags along the part with this name, between two places given in parts of its width.</summary>
    public static void Slide(string text, double from, double to)
    {
        Rectangle r = Find(text);
        Drag(r.X + (int)(r.Width * from), r.Y + r.Height / 2, r.X + (int)(r.Width * to), r.Y + r.Height / 2);
    }

    static Rectangle Find(string text)
    {
        long ms;
        Rectangle r = Wait(text, true, 3, out ms).Value;
        if (ms > 0) Late.Add("'" + text + "' " + ms + " ms");
        return r;
    }

    /// <summary>
    /// Shows everything larger, by so many steps of 25%, for programs that start from now on. Places are dots of the
    /// screen from here on; Windows no longer pretends to this script that nothing was enlarged.
    /// </summary>
    public static void Enlarge(int steps)
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4));
        SystemParametersInfo(0x9F, steps, IntPtr.Zero, 1);
        Thread.Sleep(3000);
    }

    /// <summary>Dots per inch that the program goes by; 96 when nothing is enlarged.</summary>
    public static int Dpi() { return GetDpiForWindow(Window); }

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

    public static void RightClick(int x, int y)
    {
        Move(x, y);
        Mouse(8, 0);
        Thread.Sleep(40);
        Mouse(16, 0);
        Thread.Sleep(500);
    }

    public static void MiddleClick(int x, int y)
    {
        Move(x, y);
        Mouse(32, 0);
        Thread.Sleep(40);
        Mouse(64, 0);
        Thread.Sleep(500);
    }

    public static void Wheel(int x, int y, int by)
    {
        Move(x, y);
        Mouse(0x800, by);
        Thread.Sleep(300);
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

    /// <summary>Keeps a key down until it is released.</summary>
    public static void Hold(int key) { Key((ushort)key, 0, 0); Thread.Sleep(100); }

    public static void Release(int key) { Key((ushort)key, 0, 2); Thread.Sleep(100); }

    /// <summary>Pushes the program aside and puts a folder window next to it, so that both can be seen.</summary>
    public static void Beside(IntPtr folder)
    {
        RECT a;
        GetWindowRect(Window, out a);
        SetWindowPos(Window, new IntPtr(-2), 500 - (a.R - a.L), 0, 0, 0, 0x11);
        SetWindowPos(folder, new IntPtr(-1), 500, 40, 510, 420, 0x40);
        Thread.Sleep(1000);
    }

    /// <summary>Clicks a place on the screen, wherever the program is. What comes next is not a double click.</summary>
    public static void ClickScreen(int x, int y)
    {
        SetCursorPos(x, y);
        Mouse(1, 0);
        Thread.Sleep(200);
        Mouse(2, 0);
        Thread.Sleep(40);
        Mouse(4, 0);
        Thread.Sleep(900);
    }

    /// <summary>Drags what is at the first place on the screen to the second one.</summary>
    public static void Bring(int x, int y, int tx, int ty)
    {
        SetCursorPos(x, y);
        Mouse(1, 0);
        Thread.Sleep(300);
        Mouse(2, 0);
        Thread.Sleep(300);
        for (int i = 1; i <= 20; i++)
        {
            SetCursorPos(x + (tx - x) * i / 20, y + (ty - y) * i / 20);
            Mouse(1, 0);
            Thread.Sleep(50);
        }
        Thread.Sleep(400);
        Mouse(4, 0);
        Thread.Sleep(1500);
    }

    public static void Close() { PostMessage(Window, 0x10, IntPtr.Zero, IntPtr.Zero); Thread.Sleep(800); }

    public static void Shot(string file, bool screen)
    {
        RECT a;
        GetWindowRect(Window, out a);
        if (screen)
        {
            Rectangle all = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            a = new RECT { R = all.Width, B = all.Height };
        }
        using (Bitmap b = new Bitmap(a.R - a.L, a.B - a.T))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(a.L, a.T, 0, 0, b.Size);
            b.Save(file, ImageFormat.Png);
        }
    }
}
'@
New-Item -ItemType Directory -Force $Out | Out-Null
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$CTRL = 0x11; $SHIFT = 0x10; $ALT = 0x12; $ENTER = 0x0D; $ESC = 0x1B; $END = 0x23; $DOWN = 0x28; $TAB = 0x09
$n = 0; $p = $null; $file = ''; $failed = 0; $pageWidth = 595.3; $pageHeight = 841.9; $zoom = 1; $tall = 725

function Start-Copy([string[]]$files, [string]$program = $Exe) {
    # Not through the shell, which would first ask about files from the internet.
    $start = New-Object Diagnostics.ProcessStartInfo (Resolve-Path $program).Path, (@($files | Where-Object { $_ } | ForEach-Object { "`"$_`"" }) -join ' ')
    $start.UseShellExecute = $false
    [Diagnostics.Process]::Start($start)
}
function Wait-Window {
    for ($i = 0; $i -lt 600 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
}
function Start-App([string]$sample, [string]$as, [double]$width = 420, [double]$height = 595, [string]$program = $Exe, [string]$folder = $Out, [string[]]$more = @()) {
    $script:file = ''; $script:pageWidth = $width; $script:pageHeight = $height
    if ($sample) {
        $script:file = Join-Path (Resolve-Path $folder).Path $as
        Copy-Item $(if ([IO.Path]::IsPathRooted($sample)) { $sample } else { Join-Path $Samples $sample }) $script:file -Force
    }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $script:p = Start-Copy (@($file) + $more) $program
    Wait-Window
    $ready = $clock.ElapsedMilliseconds
    Start-Sleep -Milliseconds 1200
    $size = [Ui]::Arrange($p.MainWindowHandle, 1008 * $zoom, $tall * $zoom)
    $p.Refresh()
    "{0}: window after {1} ms, client {2}, title '{3}', {4:N0} MB" -f $as, $ready, $size, $p.MainWindowTitle, ($p.WorkingSet64 / 1MB)
}
# Places on the page are given in points from its lower left corner, as in the file; the page fills the width.
# Above it there are the buttons and the names of the open files.
function At([double]$x, [double]$y) {
    $k = 671 * $zoom / $pageWidth
    [int](14 * $zoom + $x * $k), [int](93 * $zoom + ($pageHeight - $y) * $k)
}
function Click-Page([double]$x, [double]$y) {
    $a = At $x $y
    # Below the window there is the taskbar of Windows with its search box.
    if ($a[0] -lt 14 * $zoom -or $a[0] -gt 685 * $zoom -or $a[1] -lt 83 * $zoom -or $a[1] -gt ($tall - 35) * $zoom) { throw "The point $x, $y of the page is not in sight" }
    [Ui]::Click($a[0], $a[1])
}
function Drag-Page([double]$x, [double]$y, [double]$tx, [double]$ty) { $a = At $x $y; $b = At $tx $ty; [Ui]::Drag($a[0], $a[1], $b[0], $b[1]) }
# Clicks the line with this text in it, some points after its start, wherever it is on the page.
function Click-Line([string]$text, [double]$after = 25) {
    $line = & $Tests dump $file | Where-Object { $_.Contains($text) } | Select-Object -First 1
    if ("$line" -notmatch '\(([\d.-]+), ([\d.-]+)\)\s+([\d.-]+)deg') { throw "There is no line '$text'" }
    $x = [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture); $y = [double]::Parse($Matches[2], [Globalization.CultureInfo]::InvariantCulture)
    $turn = [double]::Parse($Matches[3], [Globalization.CultureInfo]::InvariantCulture) * [Math]::PI / 180
    Click-Page ($x + $after * [Math]::Cos($turn) - 4 * [Math]::Sin($turn)) ($y + $after * [Math]::Sin($turn) + 4 * [Math]::Cos($turn))
}
function Retype([string]$text) { [Ui]::Press($CTRL, 0x41); [Ui]::Type($text) }
function Shot([string]$name, [bool]$screen = $false) {
    $script:n++
    [Ui]::Shot((Join-Path (Resolve-Path $Out).Path ('{0:00}-{1}.png' -f $n, $name)), $screen)
}
# The pictures as text, for whoever can only read the log.
function Write-Shots {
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
    [Ui]::See('Đã lưu ')
}
function Stop-App {
    if ($p.HasExited) { throw "The program ended by itself with code $($p.ExitCode)" }
    [Ui]::Close()
    if (-not $p.WaitForExit(1500)) {
        Shot 'close-question'
        [Ui]::Button('Không lưu')
        if (-not $p.WaitForExit(4000)) { Shot 'does-not-close'; $p.Kill(); throw 'The program does not close' }
    }
    if ([Ui]::Late.Count) { "  came late: $([Ui]::Late -join ', ')"; [Ui]::Late.Clear() }
    "  ended with code $($p.ExitCode)"
}
# Looks for text in the saved file; with a minus in front of it, it must not be there any more.
function Expect([string[]]$texts, [string]$in = $file) {
    $dump = & $Tests dump $in
    foreach ($t in $texts) {
        $gone = $t.StartsWith('-'); $t = $t.TrimStart('-')
        $lines = @($dump | Where-Object { $_.Contains($t) })
        if (($lines.Count -gt 0) -ne $gone) { "  ok, $(if ($gone) { 'gone' } else { "found $($lines.Count) times" }): $t"; $lines | ForEach-Object { "      $_" } }
        else { $script:failed++; "  WRONG in the saved file: '$t' is $(if ($gone) { 'still there' } else { 'missing' })"; $dump | Select-Object -First 60 }
    }
}
# Makes sure that the saved file has a picture at this place, in points, give or take one.
function Expect-Picture([double]$x0, [double]$y0, [double]$x1, [double]$y1) {
    $want = $x0, $y0, $x1, $y1
    $all = @(& $Tests list $file 0 | Where-Object { $_ -match ' Image in ' })
    foreach ($line in $all) {
        if ($line -notmatch 'all (\S+) (\S+) (\S+) (\S+)') { continue }
        $is = 1..4 | ForEach-Object { [double]::Parse($Matches[$_], [Globalization.CultureInfo]::InvariantCulture) }
        if (-not (0..3 | Where-Object { [Math]::Abs($is[$_] - $want[$_]) -gt 1 })) { "  ok, a picture at $is"; return }
    }
    $script:failed++
    "  WRONG in the saved file: no picture at $want"; $all
}
# Draws the saved page and looks at one point of it.
function Expect-Color([double]$x, [double]$y, [int]$r, [int]$g, [int]$b) {
    $png = Join-Path $env:TEMP 'trang.png'
    & $Tests draw $file 0 $png | Out-Null
    $drawn = New-Object Drawing.Bitmap $png
    $c = $drawn.GetPixel([int]($x * $drawn.Width / $pageWidth), [int](($pageHeight - $y) * $drawn.Height / $pageHeight))
    $drawn.Dispose()
    if ([Math]::Abs($c.R - $r) -le 6 -and [Math]::Abs($c.G - $g) -le 6 -and [Math]::Abs($c.B - $b) -le 6) { "  ok, the colour at $x, $y is $($c.R) $($c.G) $($c.B)" }
    else { $script:failed++; "  WRONG in the saved file: the colour at $x, $y is $($c.R) $($c.G) $($c.B) instead of $r $g $b" }
}
# The window in which Windows asks for a file takes its time when it is shown for the first time.
function Wait-FileDialog {
    [Ui]::Await('ShellView', 30)
    Start-Sleep -Milliseconds 800
}
function Expect-Title([string]$title) {
    for ($i = 0; $i -lt 30; $i++) {
        $p.Refresh()
        if ($p.MainWindowTitle -eq $title) { break }
        Start-Sleep -Milliseconds 100
    }
    if ($p.MainWindowTitle -ne $title) { throw "The title is '$($p.MainWindowTitle)' instead of '$title'" }
    "  title: $title"
}
function Try-Part([string]$name, [scriptblock]$what) {
    "---- $name"
    try { . $what }
    catch {
        $script:failed++
        "FAILED: $_"
        Shot "failed-$name"
        [Ui]::List() | Select-Object -First 60
        if ($p -and -not $p.HasExited) { $p.Kill() }
    }
}

"The first time that Defender sees the fonts: $(& $Tests fonts)"
"Once more: $(& $Tests fonts)"
Try-Part 'welcome' {
    Start-App '' 'welcome'
    Shot 'welcome'
    Stop-App
    if ($Other) {
        Start-App '' 'built with csc' 420 595 $Other
        Shot 'built-with-csc'
        Stop-App
    }
}
Try-Part 'contract' {
    Start-App 'hop-dong.pdf' 'sua-chu.pdf' 595.3 841.9
    Click-Page 150 541
    # Shown at once, even while the fonts of Windows are still being read.
    [Ui]::Await('Dòng chữ', 2)
    [Ui]::Await('Máy ', 60)
    [Ui]::List()
    [Ui]::Press($END)
    [Ui]::Type(' và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt')
    Shot 'typed'
    [Ui]::Press($ENTER)
    Click-Page 510 433
    Retype '12.345.600'
    [Ui]::Press($ENTER)
    # Typing goes on after a colour was chosen.
    Click-Page 150 520
    [Ui]::Press($END)
    [Ui]::Button('Màu')
    Shot 'colours'
    [Ui]::From('Bảng màu', 65, 39)
    [Ui]::Type(' (mới)')
    Shot 'typed-after-colour'
    [Ui]::Press($ENTER)
    [Ui]::Press($CTRL, 0x53)
    Shot 'overwrite-question'
    [Ui]::Button('Ghi đè')
    Start-Sleep -Milliseconds 700
    Shot 'saved'
    [Ui]::See('Đã lưu ')
    Stop-App
    Expect 'Nguyễn Văn An và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt', '12.345.600', '-6.500.000', 'Hà Nội (mới)'
}
Try-Part 'below overlay' {
    Start-App 'duoi-overlay.pdf' 'duoi-lop-phu.pdf'
    Click-Page 100 445
    Shot 'overlay-picked'
    Click-Page 100 445
    Retype 'Đã sửa chữ dưới tấm ảnh'
    Shot 'below-overlay'
    [Ui]::Press($ENTER)
    Click-Page 97 316
    [Ui]::Button('Màu')
    [Ui]::From('Bảng màu', 117, 39)
    [Ui]::From('Góc xoay', 30, 15)
    Retype '20'
    [Ui]::Press($ENTER)
    Shot 'coloured-and-turned'
    [Ui]::Press($CTRL, 0x48)
    Shot 'see-through'
    Save-App
    Stop-App
    Expect 'Đã sửa chữ dưới tấm ảnh', '-Chữ nằm dưới một tấm ảnh'
}
Try-Part 'diagonal' {
    Start-App 'chu-cheo.pdf' 'chu-cheo.pdf'
    Click-Page 348 464
    Retype 'Chữ chéo đã sửa'
    Shot 'diagonal'
    [Ui]::Press($ENTER)
    Save-App
    Stop-App
    Expect 'Chữ chéo đã sửa', '-Góc 45 độ'
}
Try-Part 'copy format' {
    Start-App 'hop-dong-hong.pdf' 'chep-dinh-dang.pdf' 595.3 841.9
    Click-Page 150 520
    [Ui]::Button('Chép định dạng')
    Shot 'brush'
    [Ui]::See('Bấm vào từng dòng')
    Click-Page 178 498
    Shot 'format-copied'
    [Ui]::Press($ESC)
    Save-App
    Stop-App
    Expect 'Dien thoai: 0999 888 777'
}
Try-Part 'add, cover, erase' {
    Start-App 'hop-dong.pdf' 'them-che-xoa.pdf' 595.3 841.9
    [Ui]::Click(421, 23)
    Click-Page 90 805
    [Ui]::Type('Dòng thêm mới ở đầu trang')
    Shot 'added'
    [Ui]::Press($CTRL, $ENTER)
    [Ui]::Click(454, 23)
    [Ui]::See('Kéo một vùng')
    Drag-Page 478 442 536 425
    Shot 'covered'
    [Ui]::Button('Viết chữ')
    [Ui]::Type('7.000.000')
    Shot 'written-over'
    [Ui]::Press($CTRL, $ENTER)
    [Ui]::Click(489, 23)
    Drag-Page 80 604 512 553
    Shot 'erased'
    # Moving something with the mouse, to where nothing is any more.
    Drag-Page 130 499 200 578
    Shot 'moved'
    # A little more, without catching on other lines. Windows must not take Alt for the way to a menu.
    [Ui]::Hold($ALT)
    Drag-Page 200 578 204 574
    [Ui]::Release($ALT)
    Click-Page 204 574
    [Ui]::Press($END)
    [Ui]::Type(' (dời)')
    Shot 'moved-with-alt'
    [Ui]::Press($ENTER)
    Save-App
    Stop-App
    Expect 'Dòng thêm mới ở đầu trang', '7.000.000', '-Bên bán cam kết', 'Điện thoại: 0912 345 678 (dời)'
}
Try-Part 'every page' {
    Start-App 'watermark-chung.pdf' 'moi-trang.pdf'
    Click-Page 115 224.5
    Retype 'ĐÃ DUYỆT'
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 700
    Shot 'offer'
    [Ui]::Button('Sửa ở mọi trang')
    Start-Sleep -Milliseconds 900
    [Ui]::See('Đã sửa thêm 2 chỗ trên 2 trang')
    # The keyboard belongs to the page again.
    1..3 | ForEach-Object { [Ui]::Press(0x22) }
    Start-Sleep -Milliseconds 300
    Shot 'page-down'
    [Ui]::Click(775, 23)
    [Ui]::Type('3')
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 500
    Shot 'page-3'
    Save-App
    Stop-App
    Expect 'ĐÃ DUYỆT', '-BẢN NHÁP'
}
# Several files in one window. Each keeps its own changes and its own steps back.
Try-Part 'tabs' {
    $second = Join-Path (Resolve-Path $Out).Path 'tab-hai.pdf'
    $third = Join-Path (Resolve-Path $Out).Path 'tab-ba.pdf'
    Copy-Item (Join-Path $Samples 'duoi-overlay.pdf') $second -Force
    Copy-Item (Join-Path $Samples 'chu-cheo.pdf') $third -Force
    Start-App 'hop-dong.pdf' 'tab-mot.pdf' 595.3 841.9 $Exe $Out $second, $third
    [Ui]::See('Các file đang mở: tab-mot; tab-hai; tab-ba')
    Click-Page 150 541
    [Ui]::Press($END)
    [Ui]::Type(' (tab một)')
    [Ui]::Press($ENTER)
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai; tab-ba')
    [Ui]::Press($CTRL, $TAB)
    Expect-Title 'tab-hai.pdf - SuaPDF'
    $script:pageWidth = 420; $script:pageHeight = 595
    Click-Page 100 505
    Retype 'Số tiền: 8.888.000 đồng'
    # The change is not lost when another file is shown while it is being typed.
    [Ui]::Press($CTRL, $SHIFT, $TAB)
    Expect-Title 'tab-mot.pdf * - SuaPDF'
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai *; tab-ba')
    # Steps back belong to the file on the screen.
    [Ui]::Press($CTRL, 0x5A)
    [Ui]::See('Các file đang mở: tab-mot; tab-hai *; tab-ba')
    [Ui]::Press($CTRL, 0x59)
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai *; tab-ba')
    Shot 'tabs'
    [Ui]::Click(150, 62)
    Expect-Title 'tab-hai.pdf * - SuaPDF'
    Shot 'tab-2'
    [Ui]::MiddleClick(240, 62)
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai *')
    # A file that is opened in Explorer while the program runs becomes one more tab. There is no second window.
    $fourth = Join-Path (Resolve-Path $Out).Path 'tab-bon.pdf'
    Copy-Item (Join-Path $Samples 'chu-cheo.pdf') $fourth -Force
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $copy = Start-Copy $fourth
    if (-not $copy.WaitForExit(20000)) { $copy.Kill(); throw 'The second copy of the program does not end' }
    "  the second copy ended after $($clock.ElapsedMilliseconds) ms with code $($copy.ExitCode)"
    Expect-Title 'tab-bon.pdf - SuaPDF'
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai *; tab-bon')
    Shot 'tab-from-outside'
    [Ui]::Press($CTRL, 0x57)
    [Ui]::See('Các file đang mở: tab-mot *; tab-hai *')
    [Ui]::Click(40, 62)
    Expect-Title 'tab-mot.pdf * - SuaPDF'
    Save-App
    [Ui]::See('Các file đang mở: tab-mot; tab-hai *')
    # Closing the window asks about the one that is not saved, and shows it.
    [Ui]::Close()
    Expect-Title 'tab-hai.pdf * - SuaPDF'
    Shot 'tabs-close-question'
    [Ui]::Button('Lưu')
    [Ui]::Button('Ghi đè')
    if (-not $p.WaitForExit(5000)) { throw 'The program does not close' }
    "  ended with code $($p.ExitCode)"
    Expect 'Nguyễn Văn An (tab một)'
    Expect 'Số tiền: 8.888.000 đồng', '-9.999.000' $second
}
# Explorer starts the program once for each of the chosen files, all at the same time. They have to end up in one window.
Try-Part 'opened together' {
    $names = 'cung-mo-1', 'cung-mo-2', 'cung-mo-3', 'cung-mo-4'
    $files = @($names | ForEach-Object { Join-Path (Resolve-Path $Out).Path "$_.pdf" })
    foreach ($f in $files) { Copy-Item (Join-Path $Samples 'hop-dong.pdf') $f -Force }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $all = @($files | ForEach-Object { Start-Copy $_ })
    while ($clock.ElapsedMilliseconds -lt 40000 -and @($all | Where-Object { -not $_.HasExited }).Count -gt 1) { Start-Sleep -Milliseconds 50 }
    $left = @($all | Where-Object { -not $_.HasExited })
    "  $($left.Count) of $($all.Count) copies are left after $($clock.ElapsedMilliseconds) ms"
    if ($left.Count -ne 1) { $left | ForEach-Object { $_.Kill() }; throw 'There should be one window' }
    $script:p = $left[0]; $script:file = $files[0]
    Wait-Window
    Start-Sleep -Milliseconds 1200
    [Ui]::Arrange($p.MainWindowHandle, 1008, 725) | Out-Null
    $open = [Ui]::See('Các file đang mở: ')
    $open
    Shot 'opened-together'
    foreach ($name in $names) { if (-not $open.Contains($name)) { throw "$name is not open" } }
    Stop-App
}
# Pictures: pulled in one direction, pulled with Shift, another one put in, colours turned.
Try-Part 'pictures' {
    $new = Join-Path (Resolve-Path $Out).Path 'anh-moi.png'
    $b = New-Object Drawing.Bitmap 100, 50
    $g = [Drawing.Graphics]::FromImage($b)
    $g.Clear([Drawing.Color]::FromArgb(200, 40, 40))
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(40, 40, 200))), 50, 0, 50, 50)
    $g.Dispose(); $b.Save($new); $b.Dispose()
    Start-App 'anh.pdf' 'anh.pdf'
    Click-Page 80 520
    [Ui]::See('Thay ảnh…')
    Shot 'picture-chosen'
    Drag-Page 100 535 112 535
    Shot 'picture-pulled'
    Click-Page 280 520
    [Ui]::Hold($SHIFT)
    Drag-Page 300 510 308 500
    [Ui]::Release($SHIFT)
    Shot 'picture-pulled-with-shift'
    Click-Page 180 535
    [Ui]::Slide('Thanh góc màu', 0.5, 0.8)
    Shot 'picture-slider'
    Click-Page 60 520
    [Ui]::Button('Thay ảnh…')
    Wait-FileDialog
    Shot 'picture-dialog'
    [Ui]::Type($new)
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 1200
    Shot 'picture-replaced'
    [Ui]::From('Góc màu', 20, 15)
    Retype '120'
    [Ui]::Press($ENTER)
    Shot 'picture-turned'
    [Ui]::Press($CTRL, 0x5A)
    [Ui]::Press($CTRL, 0x59)
    $a = At 60 520; [Ui]::RightClick($a[0], $a[1])
    Shot 'picture-menu'
    [Ui]::Press($ESC)
    Save-App
    Stop-App
    # As wide as the picture that was pulled, but not distorted, and turned from red and blue to green and red.
    Expect-Picture 20 512 112 558
    Expect-Picture 220 503.6 310.2 560
    Expect-Color 40 535 40 200 40
    Expect-Color 90 535 200 40 40
}
# A scanned page, with the recognised text below the picture. What is written there has to look as if it had been on the paper.
Try-Part 'scanned' {
    Start-App 'trang-quet.pdf' 'trang-quet.pdf'
    Click-Page 90 530
    Shot 'scanned-line'
    Retype 'Số hợp đồng: 7/HĐ'
    [Ui]::Press($TAB)
    Retype 'Bên A: Ông Lê Nam'
    [Ui]::Press($ENTER)
    # The colours come from the paper even while something else is on the screen.
    [Ui]::Press($CTRL, 0x48)
    Click-Page 90 440
    Retype 'Bên B: Bà Mai'
    Shot 'scanned-through'
    [Ui]::Press($ENTER)
    [Ui]::Press($CTRL, 0x48)
    Start-Sleep -Milliseconds 400
    Shot 'scanned-done'
    Save-App
    Stop-App
    Expect 'Số hợp đồng: 7/HĐ', 'Bên A: Ông Lê Nam', 'Bên B: Bà Mai', 'Ngày ký: 12/03/2024', '-2024/HĐ-15', '-Hoa Sen', '-Trần Văn Bình'
    # There was writing at these places before.
    foreach ($y in 530, 485, 440) { Expect-Color 185 $y 236 224 190 }
}
Try-Part 'password' {
    Start-App 'mahoa-aes256.pdf' 'mat-khau.pdf'
    [Ui]::From('Mở', 20, -28)
    [Ui]::Type('sai')
    [Ui]::Press($ENTER)
    [Ui]::From('Mở', 20, -28)
    [Ui]::Type('mo')
    Shot 'password'
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 700
    Shot 'opened'
    Expect-Title 'mat-khau.pdf - SuaPDF'
    Stop-App
}
Try-Part 'open' {
    Start-App '' 'open'
    $script:file = Join-Path (Resolve-Path $Out).Path 'mo-file.pdf'
    Copy-Item (Join-Path $Samples 'mahoa-aes256.pdf') $file -Force
    [Ui]::Press($CTRL, 0x4F)
    Wait-FileDialog
    Shot 'open-dialog'
    [Ui]::Type($file)
    [Ui]::Press($ENTER)
    [Ui]::Await('Tài liệu có mật khẩu', 10)
    Start-Sleep -Milliseconds 300
    Shot 'open-password'
    [Ui]::Type('mo')
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 700
    Shot 'open-done'
    Expect-Title 'mo-file.pdf - SuaPDF'
    Stop-App
}
# A file that the browser of Windows made, with the real fonts of Windows.
Try-Part 'printed from the browser' {
    $pdf = if ($Printed) { Get-ChildItem $Printed -Filter *.pdf | Where-Object { 'msedge', 'chrome' -contains $_.BaseName } | Select-Object -Last 1 }
    if (-not $pdf) { throw 'There is no such file' }
    Start-App $pdf.FullName 'trinh-duyet.pdf' 595.3 841.9
    Click-Line 'viết bằng Times New Roman'
    [Ui]::Await('Dòng chữ', 2)
    [Ui]::Await('Máy có font này', 60)
    [Ui]::Press($END)
    [Ui]::Type(' - sửa lần 3: Nguyễn Thuỵ Kỹ, Ỷ Ẵ')
    Shot 'browser-typed'
    [Ui]::Press($ENTER)
    Click-Line 'viết bằng Calibri'
    [Ui]::Press($END)
    [Ui]::Type(' ẵẳẫỡỗỹỷỵ')
    [Ui]::Press($ENTER)
    Click-Line 'ĐÃ THANH TOÁN'
    Retype 'CHƯA ĐỦ TIỀN'
    Shot 'browser-stamp'
    [Ui]::Press($ENTER)
    # The words below the white box are only to be seen with the layers made faint.
    [Ui]::Press($CTRL, 0x48)
    Click-Line 'bị khung trắng che mất'
    [Ui]::Press($END)
    [Ui]::Type(' nhưng sửa được')
    Shot 'browser-below'
    [Ui]::Press($ENTER)
    [Ui]::Press($CTRL, 0x48)
    Save-App
    Shot 'browser-saved'
    Stop-App
    Expect 'sửa lần 3: Nguyễn Thuỵ Kỹ, Ỷ Ẵ', 'ẵẳẫỡỗỹỷỵ', 'CHƯA ĐỦ TIỀN', '-ĐÃ THANH TOÁN', 'bị khung trắng che mất nhưng sửa được'
}
# Two files are dragged out of a real folder window.
Try-Part 'drop' {
    Start-App '' 'drop'
    $from = Join-Path (Resolve-Path $Out).Path 'thu-muc-keo'
    New-Item -ItemType Directory -Force $from | Out-Null
    $script:file = Join-Path $from 'tha-file.pdf'
    Copy-Item (Join-Path $Samples 'chu-cheo.pdf') $file -Force
    Copy-Item (Join-Path $Samples 'hop-dong.pdf') (Join-Path $from 'tha-them.pdf') -Force
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $shell = New-Object -ComObject Shell.Application
    $shell.Open($from)
    $explorer = $null
    for ($i = 0; $i -lt 60 -and -not $explorer; $i++) {
        Start-Sleep -Milliseconds 250
        $explorer = @($shell.Windows() | Where-Object { $_.LocationURL -like '*thu-muc-keo*' })[0]
    }
    if (-not $explorer) { throw 'The folder window does not open' }
    try {
        [Ui]::Beside([IntPtr]$explorer.HWND)
        $row = $null
        $isRow = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem)
        for ($i = 0; $i -lt 40 -and -not $row; $i++) {
            Start-Sleep -Milliseconds 250
            $row = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]$explorer.HWND).FindAll('Descendants', $isRow) | Where-Object { $_.Current.Name -like 'tha-file*' } | Select-Object -First 1
        }
        Shot 'folder' $true
        if (-not $row) { throw 'The file is not in the folder window' }
        $r = $row.Current.BoundingRectangle
        "  the file is at $r"
        [Ui]::ClickScreen($r.Left + 40, $r.Top + $r.Height / 2)
        [Ui]::Press($CTRL, 0x41)
        Start-Sleep -Milliseconds 600
        [Ui]::Bring($r.Left + 40, $r.Top + $r.Height / 2, 250, 300)
        Shot 'after-dropping' $true
    }
    finally { $explorer.Quit() }
    [Ui]::Arrange($p.MainWindowHandle, 1008, 725) | Out-Null
    $p.Refresh()
    if ($p.MainWindowTitle -notlike 'tha-*.pdf - *') { throw "The dropped files are not open; the title is '$($p.MainWindowTitle)'" }
    "  the title is now '$($p.MainWindowTitle)'"
    $open = [Ui]::See('Các file đang mở: ')
    $open
    if (-not $open.Contains('tha-file') -or -not $open.Contains('tha-them')) { throw 'Not both of the files are open' }
    Shot 'dropped'
    Stop-App
}
Try-Part 'font and save as' {
    Start-App 'hop-dong.pdf' 'font.pdf' 595.3 841.9
    Click-Page 150 520
    [Ui]::Click(830, 131)
    Shot 'fonts'
    # Looking for a font and thinking better of it changes nothing, and neither does the wheel over the closed list.
    [Ui]::Type('geo')
    Shot 'font-search'
    [Ui]::Font('Georgia')
    [Ui]::Press($ESC)
    [Ui]::Font('LiberationSerif')
    [Ui]::Wheel(830, 131, -240)
    [Ui]::Font('LiberationSerif')
    [Ui]::Click(830, 131)
    [Ui]::Type('Arial')
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 300
    [Ui]::Font('Arial')
    # What is typed next goes into the line again.
    [Ui]::Press(0x23)
    [Ui]::Type('!')
    [Ui]::From('Cỡ chữ', 20, 15)
    Retype '14'
    [Ui]::Press($ENTER)
    [Ui]::Type('?')
    Shot 'font-chosen'
    $a = At 150 541; [Ui]::RightClick($a[0], $a[1])
    Shot 'menu'
    [Ui]::Press($ESC)
    $new = Join-Path (Resolve-Path $Out).Path 'ban-moi.pdf'
    [Ui]::Press($CTRL, $SHIFT, 0x53)
    Wait-FileDialog
    Shot 'save-as'
    Retype $new
    [Ui]::Press($ENTER)
    Start-Sleep -Milliseconds 1200
    Shot 'saved-as'
    Stop-App
    Expect '14.0pt ---- [ArialMT] Địa chỉ: Số 12, ngõ 34, phố Huế, Hà Nội!?' $new
}
# Defender can keep programs that it does not know from changing documents. It is off unless someone switches it on.
Try-Part 'protected folder' {
    $docs = [Environment]::GetFolderPath('MyDocuments')
    New-Item -ItemType Directory -Force $docs | Out-Null
    Start-App 'hop-dong.pdf' 'bao-ve.pdf' 595.3 841.9 $Exe $docs
    $before = (Get-FileHash $file).Hash
    Add-MpPreference -ControlledFolderAccessProtectedFolders $docs
    Set-MpPreference -EnableControlledFolderAccess Enabled
    "  protection of $docs is $((Get-MpPreference).EnableControlledFolderAccess) (1 means on)"
    $kept = $false
    for ($i = 0; $i -lt 12 -and -not $kept; $i++) {
        if ($i) { Start-Sleep -Seconds 3 }
        $probe = Join-Path $docs "thu-$i.pdf"
        $said = Join-Path $env:TEMP 'thu.txt'
        Start-Process $Tests -ArgumentList 'edit', "`"$(Join-Path (Resolve-Path $Samples).Path 'toan-tu.pdf')`"", 1, "`"$probe`"" -Wait -WindowStyle Hidden -RedirectStandardError $said
        $kept = -not (Test-Path $probe)
        Remove-Item $probe -ErrorAction SilentlyContinue
    }
    "  another unknown program is kept from writing there: $kept (try $i)"
    if ($kept) { Get-Content $said | Select-Object -First 4 | ForEach-Object { "    $_" } }
    Click-Page 150 541
    Retype 'Sửa trong thư mục được bảo vệ'
    [Ui]::Press($ENTER)
    [Ui]::Press($CTRL, 0x53)
    [Ui]::Button('Ghi đè')
    Start-Sleep -Milliseconds 1500
    Shot 'protected'
    $same = (Get-FileHash $file).Hash -eq $before
    "  the file is $(if ($same) { 'as before' } else { 'changed' })"
    Get-ChildItem $docs | ForEach-Object { "  in the folder: $($_.Name) $($_.Length)" }
    Get-WinEvent -LogName 'Microsoft-Windows-Windows Defender/Operational' -MaxEvents 30 -ErrorAction SilentlyContinue | Where-Object { 1123, 1124, 1127 -contains $_.Id } | Select-Object -First 2 | ForEach-Object { "  event $($_.Id): $($_.Message)" }
    [Ui]::Press($ESC)
    # Nothing unsaved may be left, or the program asks before it closes.
    if ($same) { [Ui]::Press($CTRL, 0x5A) }
    Stop-App
}
Set-MpPreference -EnableControlledFolderAccess Disabled -ErrorAction SilentlyContinue
# Most laptops show everything enlarged.
foreach ($percent in 125, 150) {
    Try-Part "enlarged to $percent" {
        if ($percent -eq 125) { Set-DisplayResolution -Width 1920 -Height 1080 -Force; Start-Sleep -Seconds 2 }
        [Ui]::Enlarge(($percent - 100) / 25)
        $script:zoom = $percent / 100; $script:tall = 640
        Start-App '' "enlarged-$percent"
        "  $([Ui]::Dpi()) dots per inch"
        if ([Ui]::Dpi() -ne 96 * $zoom) { throw 'The program does not see that the screen is enlarged' }
        Shot "enlarged-$percent-welcome"
        Stop-App
        Start-App 'hop-dong.pdf' "phong-to-$percent.pdf" 595.3 841.9
        Click-Page 150 541
        [Ui]::Press($END)
        [Ui]::Type(' và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt')
        [Ui]::Button('Màu')
        Shot "enlarged-$percent-typed"
        [Ui]::Press($ESC)
        [Ui]::Press($CTRL, 0x53)
        Shot "enlarged-$percent-question"
        [Ui]::Button('Ghi đè')
        Start-Sleep -Milliseconds 700
        [Ui]::See('Đã lưu ')
        Stop-App
        Expect 'Nguyễn Văn An và bà Trần Thị Bưởi, số 5 ngõ Hoàng Quốc Việt'
        Start-App 'duoi-overlay.pdf' "phong-to-lop-phu-$percent.pdf"
        Click-Page 100 445
        Click-Page 100 445
        Retype 'Đã sửa chữ dưới tấm ảnh'
        Shot "enlarged-$percent-below"
        [Ui]::Press($ENTER)
        Save-App
        Stop-App
        Expect 'Đã sửa chữ dưới tấm ảnh', '-Chữ nằm dưới một tấm ảnh'
        Start-App 'anh.pdf' "phong-to-anh-$percent.pdf"
        Click-Page 80 520
        Drag-Page 100 535 112 535
        Shot "enlarged-$percent-picture"
        Save-App
        Stop-App
        Expect-Picture 20 510 112 560
        Start-App 'mahoa-aes256.pdf' "phong-to-mat-khau-$percent.pdf"
        [Ui]::From('Mở', 20, -28 * $zoom)
        [Ui]::Type('mo')
        Shot "enlarged-$percent-password"
        [Ui]::Press($ENTER)
        Start-Sleep -Milliseconds 700
        Shot "enlarged-$percent-opened"
        Expect-Title "phong-to-mat-khau-$percent.pdf - SuaPDF"
        Stop-App
    }
}
[Ui]::Enlarge(0)
Write-Shots
"$failed problems"
exit [Math]::Min($failed, 1)
