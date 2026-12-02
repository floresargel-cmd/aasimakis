[CmdletBinding()]
param([string]$ApplicationDirectory = (Split-Path $PSScriptRoot -Parent), [switch]$CheckLive,
    [ValidateRange(1,2)][int]$Press = 1, [string]$SettingsPath,
    [string]$ReportDirectory = (Join-Path $env:TEMP ('ApexWpfDeployment-'+[guid]::NewGuid().ToString('N'))))
$ErrorActionPreference = 'Stop'
$exe = Join-Path $ApplicationDirectory 'ApexStackPlan.Wpf.exe'
if (!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath ($exe+'.config'))) { throw 'The WPF executable or .NET configuration is missing.' }
$release = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction SilentlyContinue).Release
if ($release -lt 528040) { throw 'Install .NET Framework 4.8 or later before running WPF.' }
if (!$SettingsPath) {
    foreach ($candidate in @((Join-Path $env:LOCALAPPDATA 'ApexStackPlan.Wpf\app.ini'),(Join-Path $env:ProgramData 'APEX\StackingPlan\app.ini'),(Join-Path $ApplicationDirectory 'app.ini'))) {
        if (Test-Path -LiteralPath $candidate) { $SettingsPath=$candidate; break }
    }
}
[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($ReportDirectory)) | Out-Null
function Invoke-Verification([string[]]$Arguments, [string]$Report) {
    # Paths are quoted explicitly for Windows PowerShell's Start-Process argument join.
    foreach ($argument in $Arguments) { if ($argument.Contains('"')) { throw 'A verification argument contains an invalid quote.' } }
    $process = Start-Process -FilePath $exe -ArgumentList ($Arguments | ForEach-Object { '"'+$_+'"' }) -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(120000)) { Stop-Process -Id $process.Id; throw 'Verification timed out.' }
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $Report) -or !(Get-Content -LiteralPath $Report -Raw).StartsWith('PASS:')) { throw ('Verification failed. Review '+$Report) }
}
$image = Join-Path $ReportDirectory 'layout.png'
Invoke-Verification @('--verify',$image) ($image+'.result.txt')
if ($CheckLive) {
    if (!$SettingsPath -or !(Test-Path -LiteralPath $SettingsPath)) { throw 'Supply a configured -SettingsPath for read-only live verification.' }
    $report = Join-Path $ReportDirectory ('live-press'+$Press+'.txt')
    Invoke-Verification @('--verify-live',[IO.Path]::GetFullPath($SettingsPath),$Press.ToString(),$report) $report
}
[pscustomobject]@{ Version=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion; SettingsPath=$SettingsPath; OfflineVerification='PASS'; ReadOnlyLiveChecked=[bool]$CheckLive; ReportDirectory=$ReportDirectory }
