# Makes PDF files the way people do on Windows, with the real fonts of Windows: printed from the browser, from a program
# through "Microsoft Print to PDF" and from WordPad. Then every line gets letters that the file has no glyphs for.
# usage: powershell -File printed.ps1 -Tests Tests.exe -Out DIR -Pictures DIR
param([string]$Tests, [string]$Out, [string]$Pictures)
Add-Type -AssemblyName System.Drawing
[Console]::OutputEncoding = [Text.Encoding]::UTF8
New-Item -ItemType Directory -Force $Out, $Pictures | Out-Null
$Out = (Resolve-Path $Out).Path; $Pictures = (Resolve-Path $Pictures).Path
$bad = 0; $made = 0
$have = (New-Object Drawing.Text.InstalledFontCollection).Families | ForEach-Object { $_.Name }
$fonts = 'Times New Roman', 'Arial', 'Calibri', 'Cambria', 'Segoe UI', 'Tahoma', 'Verdana', 'Georgia', 'Courier New', 'Consolas', 'Microsoft Sans Serif' | Where-Object { $have -contains $_ }
"Fonts here: $($fonts -join ', ')"

function Wait-File([string]$file, [int]$seconds) {
    for ($i = 0; $i -lt $seconds * 4; $i++) {
        if ((Test-Path $file) -and (Get-Item $file).Length -gt 0) {
            try { [IO.File]::Open($file, 'Open', 'Read', 'None').Close(); return $true } catch { }
        }
        Start-Sleep -Milliseconds 250
    }
    return $false
}

# ---- the browser: a contract with a slanted stamp, a see-through layer, words below a white box and a watermark
$lines = foreach ($f in $fonts) {
    "<p style=`"font-family:'$f'`">Hợp đồng số 15 viết bằng $f, <b>phần này in đậm</b></p>"
    "<p style=`"font-family:'$f'`"><i>Ngày ký: 02 tháng 09, dòng nghiêng $f</i></p>"
}
$html = @"
<!DOCTYPE html><html lang="vi"><head><meta charset="utf-8"><style>
@page { size: A4; margin: 15mm } body { font: 12pt 'Times New Roman'; position: relative } p { margin: 5pt 0 }
h1 { font: bold 16pt 'Times New Roman'; text-align: center } td { border: 1px solid #555; padding: 3pt 8pt } td + td { text-align: right }
.stamp { position: absolute; left: 330pt; top: 330pt; transform: rotate(-24deg); color: #b00; font: bold 20pt Arial; border: 3px solid #b00; padding: 4pt 10pt; white-space: nowrap }
.mark { position: absolute; left: 40pt; top: 300pt; transform: rotate(-45deg); color: #000; opacity: .12; font: bold 70pt Arial }
.glass { position: absolute; left: 200pt; top: 445pt; width: 230pt; height: 22pt; background: rgba(255, 210, 0, .5) }
.box { position: absolute; left: 200pt; top: 470pt; width: 230pt; height: 22pt; background: #fff }
.under { position: absolute; left: 204pt; margin: 0; font-size: 12pt }
</style></head><body>
<h1>CỘNG HOÀ XÃ HỘI CHỦ NGHĨA VIỆT NAM</h1>$($lines -join "`n")
<table style="border-collapse: collapse; font: 11pt Arial"><tr><td>Máy in laser</td><td>3.250.000</td></tr><tr><td>Giấy in</td><td>75.000</td></tr></table>
<p class="under" style="top:449pt">Dòng nằm dưới lớp màu trong suốt</p><p class="under" style="top:474pt">Dòng bị khung trắng che mất</p>
<div class="glass"></div><div class="box"></div><div class="stamp">ĐÃ THANH TOÁN</div><div class="mark">BẢN SAO</div>
</body></html>
"@
$page = Join-Path $Out 'trang.html'
[IO.File]::WriteAllText($page, $html, (New-Object Text.UTF8Encoding $true))
$browser = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" | Where-Object { Test-Path $_ }
foreach ($b in $browser) {
    $pdf = Join-Path $Out ([IO.Path]::GetFileNameWithoutExtension($b) + '.pdf')
    Start-Process $b -ArgumentList '--headless=new', '--disable-gpu', '--no-first-run', '--no-pdf-header-footer', "--user-data-dir=`"$(Join-Path $env:TEMP "in-$([IO.Path]::GetFileNameWithoutExtension($b))")`"", "--print-to-pdf=`"$pdf`"", "`"$(([Uri]$page).AbsoluteUri)`""
    if (-not (Wait-File $pdf 60)) { "$b made no PDF" }
}

# ---- a program that draws its page itself, like many accounting programs
$printer = 'Microsoft Print to PDF'
if (@([Drawing.Printing.PrinterSettings]::InstalledPrinters) -notcontains $printer) {
    "There is no printer '$printer' yet"
    Enable-WindowsOptionalFeature -Online -FeatureName Printing-PrintToPDFServices-Features -All -NoRestart -ErrorAction SilentlyContinue | Out-Null
}
if (@([Drawing.Printing.PrinterSettings]::InstalledPrinters) -contains $printer) {
    try {
        $pdf = Join-Path $Out 'may-in.pdf'
        $doc = New-Object Drawing.Printing.PrintDocument
        $doc.PrintController = New-Object Drawing.Printing.StandardPrintController
        $doc.PrinterSettings.PrinterName = $printer
        $doc.PrinterSettings.PrintToFile = $true
        $doc.PrinterSettings.PrintFileName = $pdf
        $doc.add_PrintPage({
            param($sender, $e)
            $g = $e.Graphics; $ink = [Drawing.Brushes]::Black; $y = 60
            foreach ($f in $fonts) {
                $g.DrawString("Hoá đơn số 27 viết bằng $f", (New-Object Drawing.Font $f, 12), $ink, 60, $y)
                $g.DrawString("In đậm $f", (New-Object Drawing.Font $f, 12, ([Drawing.FontStyle]::Bold)), $ink, 480, $y)
                $y += 30
            }
            $font = New-Object Drawing.Font 'Times New Roman', 14
            $g.DrawString('Dòng bị khung trắng che mất', $font, $ink, 60, $y + 20)
            $g.FillRectangle([Drawing.Brushes]::White, 50, $y + 15, 320, 34)
            $g.TranslateTransform(420, $y + 160)
            $g.RotateTransform(-30)
            $g.DrawString('Chữ chéo góc ba mươi độ', $font, [Drawing.Brushes]::Firebrick, 0, 0)
        })
        $doc.Print()
        if (-not (Wait-File $pdf 60)) { 'The printer made no PDF' }
    }
    catch { "Printing failed: $_" }

    # ---- WordPad, which prints without questions to a printer whose port is a file
    $wordpad = "$env:ProgramFiles\Windows NT\Accessories\wordpad.exe"
    if (Test-Path $wordpad) {
        try {
            $pdf = Join-Path $Out 'wordpad.pdf'
            $rtf = Join-Path $Out 'thu.rtf'
            $body = foreach ($i in 0..($fonts.Count - 1)) { "\pard\f$i\fs24 Bi\u234?n b\u7843?n s\u7889? 8 vi\u7871?t b\u7857?ng $($fonts[$i]) \b in \u273?\u7853?m\b0\par" }
            $table = foreach ($i in 0..($fonts.Count - 1)) { "{\f$i\fnil $($fonts[$i]);}" }
            [IO.File]::WriteAllText($rtf, "{\rtf1\ansi\deff0{\fonttbl$($table -join '')}`r`n$($body -join "`r`n")\pard\qr\f0 C\u259?n ph\u7843?i trang gi\u7845?y\par}", [Text.Encoding]::ASCII)
            Add-PrinterPort -Name $pdf -ErrorAction Stop
            Add-Printer -Name 'Ra file' -DriverName 'Microsoft Print To PDF' -PortName $pdf -ErrorAction Stop
            Start-Process $wordpad -ArgumentList '/pt', "`"$rtf`"", '"Ra file"'
            if (-not (Wait-File $pdf 60)) { 'WordPad made no PDF' }
        }
        catch { "WordPad failed: $_" }
    }
    else { 'There is no WordPad here' }
}

# ---- the checks
foreach ($f in Get-ChildItem $Out -Filter *.pdf | Where-Object { $_.Name -notlike 'moi-*' }) {
    $made++
    "==== $($f.Name), $($f.Length) bytes"
    & $Tests dump $f.FullName | Select-Object -First 60
    $said = & $Tests letters $f.FullName 0 (Join-Path $Out "moi-$($f.Name)")
    if ($LASTEXITCODE) { $bad++ }
    $said
    # The file was made here, so every font in it has to be found again.
    $lost = @($said | Where-Object { $_.Contains('(not installed)') }).Count
    if ($lost) { $bad++; "$lost lines whose font is not recognised" }
    # Nothing in it is justified, even where two lines happen to be equally long.
    $both = @(& $Tests align $f.FullName | Where-Object { $_.StartsWith('Both') })
    if ($both.Count) { $bad++; "$($both.Count) lines taken as justified:"; $both }
    foreach ($c in 'edit', 'rewrite', 'shapes', 'broken', 'session') {
        $log = Join-Path $Out "$($f.BaseName)-$c.txt"
        & $Tests $c $f.FullName > $log 2>&1
        $code = $LASTEXITCODE
        "{0,-18} {1,-8} exit {2}  {3}" -f $f.BaseName, $c, $code, (Get-Content $log | Where-Object { $_ -match 'problems' } | Select-Object -Last 1)
        if ($code) { $bad++; Get-Content $log | Select-Object -First 30 }
    }
    & $Tests draw $f.FullName 0 (Join-Path $Pictures "in-$($f.BaseName)-truoc.png")
    & $Tests draw (Join-Path $Out "moi-$($f.Name)") 0 (Join-Path $Pictures "in-$($f.BaseName)-sau.png")
}
# ---- characters that no font of the file has; on Windows many fonts with such characters are in collections (.ttc)
$from = Get-ChildItem $Out -Filter *.pdf | Where-Object { $_.Name -notlike 'moi-*' } | Select-Object -First 1
if ($from) {
    $to = Join-Path $Out 'moi-chu-han.pdf'
    $said = & $Tests apply $from.FullName 0 'Times New Roman' $to 'text=Chữ Hán 中文 日本 한국 và ký hiệu ☑ ✓ →'
    "==== other characters in $($from.Name)"
    $said
    if (-not (@($said) -match 'found: Chữ Hán 中文 日本 한국 và ký hiệu ☑ ✓ →')) { $bad++; 'Some characters are missing' }
    & $Tests draw $to 0 (Join-Path $Pictures 'in-chu-han.png')
}
"$made files made, $bad runs with problems"
if (-not $made) { exit 1 }
exit [Math]::Min($bad, 1)
