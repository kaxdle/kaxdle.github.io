# Drives the program with mouse and keyboard on a real Windows desktop and takes pictures of it.
# usage: powershell -File ui.ps1 -Exe dist\SuaPDF.exe -Samples tests\samples -Out DIR
param([string]$Exe, [string]$Samples, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing, System.Windows.Forms -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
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

    public static IntPtr Window;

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
$CTRL = 0x11; $ENTER = 0x0D; $ESC = 0x1B; $END = 0x23; $script:n = 0; $script:p = $null

function Start-App([string]$sample, [string]$as) {
    $file = ''
    if ($sample) { $file = Join-Path $Out $as; Copy-Item (Join-Path $Samples $sample) $file -Force }
    $script:clock = [Diagnostics.Stopwatch]::StartNew()
    $script:p = if ($file) { Start-Process $Exe -ArgumentList "`"$file`"" -PassThru } else { Start-Process $Exe -PassThru }
    for ($i = 0; $i -lt 100 -and $p.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
    $ready = $clock.ElapsedMilliseconds
    Start-Sleep -Milliseconds 900
    $size = [Ui]::Arrange($p.MainWindowHandle, 1232, 783)
    $p.Refresh()
    Write-Host ("{0}: window after {1} ms, client {2}, title '{3}', {4:N0} MB" -f $as, $ready, $size, $p.MainWindowTitle, ($p.WorkingSet64 / 1MB))
}
function Shot([string]$name) {
    $script:n++
    [Ui]::Shot((Join-Path $Out ('{0:00}-{1}.png' -f $script:n, $name)))
}
function Stop-App {
    if ($p.HasExited) { throw "The program ended by itself with code $($p.ExitCode)" }
    [Ui]::Close()
    if (-not $p.WaitForExit(1500)) {
        # Unsaved work: the question has the answers save, do not save, cancel.
        Shot 'close-question'
        [Ui]::Press(0x27); [Ui]::Press($ENTER)
        if (-not $p.WaitForExit(4000)) { Shot 'does-not-close'; $p.Kill(); throw 'The program does not close' }
    }
    Write-Host "ended with code $($p.ExitCode)"
}

Start-App '' 'welcome'
Shot 'welcome'
Stop-App

Start-App 'hop-dong.pdf' 'sua-chu.pdf'
Shot 'open'
[Ui]::Click(320, 512)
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
[Ui]::Press($ENTER)
Start-Sleep -Milliseconds 700
Shot 'saved'
Stop-App

Start-App 'duoi-overlay.pdf' 'duoi-lop-phu.pdf'
[Ui]::Click(250, 380)
Shot 'overlay-picked'
[Ui]::Click(250, 380)
[Ui]::Press($CTRL, 0x41)
[Ui]::Type('Đã sửa chữ dưới tấm ảnh')
Shot 'below-overlay'
[Ui]::Press($ENTER)
[Ui]::Click(220, 655)
[Ui]::Click(1010, 130)
Shot 'colours'
[Ui]::Click(1010, 200)
[Ui]::Click(1060, 202)
[Ui]::Press($CTRL, 0x41)
[Ui]::Type('20')
[Ui]::Press($ENTER)
Shot 'coloured-and-turned'
[Ui]::Press($CTRL, 0x53)
[Ui]::Press($ENTER)
Start-Sleep -Milliseconds 700
Stop-App

Start-App 'chu-cheo.pdf' 'chu-cheo.pdf'
[Ui]::Click(755, 340)
[Ui]::Press($CTRL, 0x41)
[Ui]::Type('Chữ chéo đã sửa')
Shot 'diagonal'
[Ui]::Press($ENTER)
[Ui]::Click(1000, 98)
[Ui]::Press($CTRL, 0x53)
[Ui]::Press($ENTER)
Start-Sleep -Milliseconds 700
Stop-App

Start-App 'hop-dong-hong.pdf' 'chep-dinh-dang.pdf'
[Ui]::Click(343, 543)
[Ui]::Click(1017, 347)
[Ui]::Click(283, 578)
Shot 'format-copied'
[Ui]::Press($ESC)
Stop-App
Write-Host 'All steps done'
