# Sets Microsoft Defender up as on a new PC: everything on, no folder left out, asking the cloud. On the build machine
# it is switched off and leaves out whole drives. Then proves with a harmless test file that it really watches.
$mp = "$env:ProgramFiles\Windows Defender\MpCmdRun.exe"
$old = Get-MpPreference
"left out before: $($old.ExclusionPath) $($old.ExclusionProcess) $($old.ExclusionExtension)"
foreach ($p in $old.ExclusionPath) { if ($p) { Remove-MpPreference -ExclusionPath $p } }
foreach ($p in $old.ExclusionProcess) { if ($p) { Remove-MpPreference -ExclusionProcess $p } }
foreach ($p in $old.ExclusionExtension) { if ($p) { Remove-MpPreference -ExclusionExtension $p } }
$on = @(
    @{ DisableRealtimeMonitoring = $false }, @{ DisableBehaviorMonitoring = $false }, @{ DisableIOAVProtection = $false },
    @{ DisableScriptScanning = $false }, @{ DisableArchiveScanning = $false }, @{ DisableBlockAtFirstSeen = $false },
    @{ MAPSReporting = 'Advanced' }, @{ SubmitSamplesConsent = 'SendSafeSamples' }, @{ PUAProtection = 'Enabled' })
foreach ($o in $on) { try { Set-MpPreference @o -ErrorAction Stop } catch { "  $($o.Keys) cannot be set: $($_.Exception.Message)" } }
for ($i = 0; $i -lt 90 -and -not (Get-MpComputerStatus).RealTimeProtectionEnabled; $i++) { Start-Sleep -Seconds 2 }
Get-MpComputerStatus | Format-List RealTimeProtectionEnabled, BehaviorMonitorEnabled, IoavProtectionEnabled, OnAccessProtectionEnabled, AntivirusSignatureVersion
Get-MpPreference | Format-List ExclusionPath, MAPSReporting, SubmitSamplesConsent, DisableBlockAtFirstSeen, PUAProtection
& $mp -ValidateMapsConnection | Select-Object -Last 2
# The standard antivirus test text, in two halves so that this script is not found itself.
$control = Join-Path $env:TEMP 'watch.txt'
$caught = $false
try {
    [IO.File]::WriteAllText($control, 'X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR' + '-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*')
    for ($i = 0; $i -lt 20 -and -not $caught; $i++) { Start-Sleep -Milliseconds 500; [IO.File]::ReadAllText($control) | Out-Null }
}
catch { $caught = $true; "Defender watches: $($_.Exception.InnerException.Message)" }
if (-not $caught) { 'Defender does not react to the test file, so nothing that follows runs under its eyes.'; exit 1 }
exit 0
