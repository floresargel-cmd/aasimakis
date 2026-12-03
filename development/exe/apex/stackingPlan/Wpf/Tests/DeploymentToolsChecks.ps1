[CmdletBinding()]
param([Parameter(Mandatory)][string]$ApplicationPath)
$ErrorActionPreference='Stop'
if ([IntPtr]::Size -ne 4 -or $PSVersionTable.PSEdition -eq 'Core') {
    & (Join-Path $env:WINDIR 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -File $PSCommandPath -ApplicationPath $ApplicationPath
    if ($LASTEXITCODE -ne 0) { throw 'The x86 .NET Framework deployment checks failed.' }
    return
}
$source=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$script=Join-Path $source 'Wpf\Deployment\Import-WpfSettings.ps1'
$fixture=Join-Path $env:TEMP ('ApexSettingsImportChecks_'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
function Assert-Check([bool]$Condition,[string]$Message) { if(!$Condition) { throw $Message } }
try {
    $original=Join-Path $fixture 'legacy.ini'; $destination=Join-Path $fixture 'machine'; $whatIf=Join-Path $fixture 'what-if'
    $text=@'
[Environment]
UseLocalDb=false
[Database.Main.Remote]
Server=fixture-main.invalid
Database=fixture
User=fixture-only
Password=fixture-only
[Runtime]
GlobalPressNumber=1
[Drawings]
RootDirectory=\\fixture.invalid\drawings
[Wpf.Plc]
Enabled=true
Host=fixture-plc.invalid
Press=1
Route=direct
enabled=TRUE
'@
    [IO.File]::WriteAllText($original,$text)
    & $script -SettingsSource $original -DestinationDirectory $whatIf -WhatIf | Out-Null
    Assert-Check (!(Test-Path -LiteralPath $whatIf)) 'WhatIf wrote settings.'
    $result=& $script -SettingsSource $original -DestinationDirectory $destination
    Assert-Check ([IO.File]::ReadAllText($original) -eq $text) 'Import changed the source configuration.'
    $assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ApplicationPath).Path)
    $load=$assembly.GetType('ApexStackPlan.Wpf.ProductionConnectionSettings').GetMethod('Load')
    $settings=$load.Invoke($null,@($result.SettingsPath))
    $plcProperty=$settings.GetType().GetProperty('Plc',[Reflection.BindingFlags]'Instance,NonPublic')
    $plc=$plcProperty.GetValue($settings,$null)
    $enabledField=$plc.GetType().GetField('Enabled',[Reflection.BindingFlags]'Instance,NonPublic')
    $pressField=$plc.GetType().GetField('Press',[Reflection.BindingFlags]'Instance,NonPublic')
    Assert-Check ($settings.Press -eq 1 -and !$enabledField.GetValue($plc)) 'Import failed to preserve the press or disable PLC.'
    [xml]$imported=[IO.File]::ReadAllText($result.SettingsPath)
    Assert-Check ($imported.configuration.startup.supportedRuntime.sku -eq '.NETFramework,Version=v4.8') 'Import lost the runtime configuration.'
    $first=[IO.File]::ReadAllText($result.SettingsPath)
    $refused=$false; try { & $script -SettingsSource $original -DestinationDirectory $destination | Out-Null } catch { $refused=$true }
    Assert-Check ($refused -and [IO.File]::ReadAllText($result.SettingsPath) -eq $first) 'Existing settings were overwritten without explicit replacement.'
    $result=& $script -SettingsSource $original -DestinationDirectory $destination -Press 2 -ReplaceExisting
    Assert-Check ($result.BackupPath -and [IO.File]::ReadAllText($result.BackupPath) -eq $first) 'Replacement did not preserve the exact previous configuration.'
    $settings=$load.Invoke($null,@($result.SettingsPath))
    $plc=$plcProperty.GetValue($settings,$null)
    Assert-Check ($settings.Press -eq 2 -and $pressField.GetValue($plc) -eq 2 -and !$enabledField.GetValue($plc)) 'Press override/duplicate PLC keys were not handled correctly.'
    $builder=[Data.SqlClient.SqlConnectionStringBuilder]::new($settings.ConnectionString)
    $originalSettings=$load.Invoke($null,@($original.ToString()))
    Assert-Check ($builder.Password -eq 'fixture-only' -and $settings.DrawingDirectory -eq $originalSettings.DrawingDirectory) 'Import changed credentials or drawing-path escaping.'
    $bad=Join-Path $fixture 'bad.ini'; [IO.File]::WriteAllText($bad,"[Database.Main.Remote]`r`nServer=`r`nDatabase=")
    $refused=$false; try { & $script -SettingsSource $bad -DestinationDirectory (Join-Path $fixture 'bad') | Out-Null } catch { $refused=$true }
    Assert-Check ($refused -and !(Test-Path -LiteralPath (Join-Path $fixture 'bad'))) 'Incomplete settings were imported.'
    Write-Output 'PASS: import preview, source preservation, no overwrite, atomic replacement backup, press override, disabled PLC including duplicate keys, settings parser and credential/path preservation. No live endpoints contacted.'
} finally {
    $full=[IO.Path]::GetFullPath($fixture)
    if ((Split-Path $full -Parent).TrimEnd('\') -ine [IO.Path]::GetTempPath().TrimEnd('\') -or !(Split-Path $full -Leaf).StartsWith('ApexSettingsImportChecks_')) { throw 'Unexpected settings fixture cleanup target.' }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}
