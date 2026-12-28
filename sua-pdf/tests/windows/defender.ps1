# Scans the program with Microsoft Defender. A harmless test file proves that the scanner really works.
param([string]$Paths)
$mp = "$env:ProgramFiles\Windows Defender\MpCmdRun.exe"
& $mp -SignatureUpdate | Select-Object -Last 3
Get-MpComputerStatus | Format-List AMServiceEnabled, AntivirusEnabled, RealTimeProtectionEnabled, BehaviorMonitorEnabled, AMEngineVersion, AntivirusSignatureVersion, AntivirusSignatureLastUpdated
$bad = 0
# What it said while the program was running; the test files do not count.
$said = @(Get-MpThreatDetection | Where-Object { "$($_.Resources)" -notmatch 'watch\.txt|control\.txt' })
"Reports about anything but the test file: $($said.Count)"
if ($said) { $bad++; $said | Format-List ThreatID, Resources, InitialDetectionTime, ProcessName }
foreach ($p in $Paths -split ',') {
    $full = (Resolve-Path $p).Path
    $o = & $mp -Scan -ScanType 3 -File $full -DisableRemediation
    "exit $LASTEXITCODE  $full  $($o | Select-Object -Last 1)"
    if ($LASTEXITCODE -ne 0) { $bad++; $o }
}
# The standard antivirus test text, in two halves so that this script is not found itself.
$control = Join-Path $env:TEMP 'control.txt'
Set-MpPreference -DisableRealtimeMonitoring $true
[IO.File]::WriteAllText($control, 'X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR' + '-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*')
& $mp -Scan -ScanType 3 -File $control -DisableRemediation | Out-Null
"exit $LASTEXITCODE  for the test file (2 means that Defender finds things)"
if ($LASTEXITCODE -ne 2) { 'The scanner did not find the test file, so the results above mean nothing.'; $bad++ }
Remove-Item $control -ErrorAction SilentlyContinue
exit [Math]::Min($bad, 1)
