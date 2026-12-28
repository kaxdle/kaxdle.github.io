# Runs the tests of the core on all samples, with the fonts of this Windows.
param([string]$Tests, [string]$Samples, [string]$Out)
New-Item -ItemType Directory -Force $Out | Out-Null
$bad = 0
foreach ($f in Get-ChildItem $Samples -Filter *.pdf) {
    $env:PASSWORD = if ($f.BaseName -eq 'mahoa-aes256') { 'mo' } else { '' }
    foreach ($c in 'edit', 'rewrite', 'shapes', 'pictures', 'broken', 'session', 'letters') {
        $log = Join-Path $Out "$($f.BaseName)-$c.txt"
        & $Tests $c $f.FullName > $log 2>&1
        $code = $LASTEXITCODE
        $last = Get-Content $log | Where-Object { $_ -match 'problems' } | Select-Object -Last 1
        "{0,-18} {1,-8} exit {2}  {3}" -f $f.BaseName, $c, $code, $last
        if ($code -ne 0) { $bad++; Get-Content $log | Select-Object -First 30 }
    }
}
$env:PASSWORD = ''
foreach ($f in Get-ChildItem $Samples -Filter *.txt) {
    & $Tests lines (Join-Path $Samples "$($f.BaseName).pdf") $f.FullName
    if ($LASTEXITCODE -ne 0) { $bad++ }
}
& $Tests ink (Join-Path $Samples 'hop-dong.pdf') | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { $bad++ }
& $Tests fonts (Join-Path $Samples 'hop-dong.pdf')
"$bad runs with problems"
exit [Math]::Min($bad, 1)
