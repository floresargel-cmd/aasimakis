[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$SettingsSource,
    [string]$DestinationDirectory = (Split-Path $PSScriptRoot -Parent),
    [ValidateRange(1,2)][int]$Press,
    [switch]$ReplaceExisting
)
$ErrorActionPreference = 'Stop'
$sourcePath = (Resolve-Path -LiteralPath $SettingsSource).Path
$destinationPath = [IO.Path]::GetFullPath((Join-Path $DestinationDirectory 'ApexStackPlan.Wpf.exe.config'))
if ($sourcePath -eq $destinationPath) { throw 'Choose a separate source file; the installed settings are not an import source.' }
if ((Test-Path -LiteralPath $destinationPath) -and !$ReplaceExisting) { throw 'Settings already exist. Review them or use -ReplaceExisting to retain a backup and replace them.' }
$values = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
if ($sourcePath.EndsWith('.ini',[StringComparison]::OrdinalIgnoreCase)) {
    $section = ''
    foreach ($line in [IO.File]::ReadAllLines($sourcePath)) {
        $trimmed = $line.Trim()
        if (!$trimmed -or $trimmed.StartsWith(';') -or $trimmed.StartsWith('#')) { continue }
        if ($trimmed -match '^\[([^\]]+)\]$') { $section=$Matches[1]; continue }
        if ($trimmed -match '^([^=]+)=(.*)$') {
            $key=$Matches[1].Trim(); $value=$Matches[2].Trim()
            if ($value.Length -ge 2 -and $value.StartsWith('"') -and $value.EndsWith('"')) { $value=$value.Substring(1,$value.Length-2) }
            $value=[regex]::Replace($value, '\\([\\"nrt])', [Text.RegularExpressions.MatchEvaluator]{ param($match)
                switch -CaseSensitive ($match.Groups[1].Value) { 'n' { "`n" }; 'r' { "`r" }; 't' { "`t" }; default { $match.Groups[1].Value } }
            })
            $name=if ($section) { $section+'/'+$key } else { $key }
            $values[$name]=$value
        }
    }
} else {
    [xml]$sourceConfig=[IO.File]::ReadAllText($sourcePath)
    foreach ($entry in $sourceConfig.configuration.appSettings.add) { $values[$entry.key]=$entry.value }
}
$profile = if ($values['Environment/UseLocalDb'] -in @('true','1')) { 'Database.Main.Local/' } else { 'Database.Main.Remote/' }
if ([string]::IsNullOrWhiteSpace($values[$profile+'Server']) -or [string]::IsNullOrWhiteSpace($values[$profile+'Database'])) { throw 'The selected main database profile needs a server and database. No settings were written.' }
$values['Wpf.Plc/Enabled']='false'
if ($PSBoundParameters.ContainsKey('Press')) { $values['Runtime/GlobalPressNumber']=$Press.ToString(); $values['Wpf.Plc/Press']=$Press.ToString() }
# Keep runtime/binding configuration while replacing application settings.
[xml]$configuration=if (Test-Path -LiteralPath $destinationPath) { [IO.File]::ReadAllText($destinationPath) } else { '<configuration><startup useLegacyV2RuntimeActivationPolicy="false"><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8" /></startup></configuration>' }
$appSettings=$configuration.configuration.SelectSingleNode('appSettings')
if ($appSettings) { $configuration.configuration.RemoveChild($appSettings) | Out-Null }
$appSettings=$configuration.CreateElement('appSettings')
$configuration.configuration.PrependChild($appSettings) | Out-Null
foreach ($key in ($values.Keys | Sort-Object)) {
    $entry=$configuration.CreateElement('add'); $entry.SetAttribute('key',$key); $entry.SetAttribute('value',$values[$key]); $appSettings.AppendChild($entry) | Out-Null
}
if (!$PSCmdlet.ShouldProcess($destinationPath, 'Import workstation settings with PLC disabled; preserve any existing file as a backup')) { return }
$folder = Split-Path $destinationPath -Parent
[IO.Directory]::CreateDirectory($folder) | Out-Null
if ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Settings directory must not be a junction or symbolic link.' }
# Protect shared machine credentials: operators can read, administrators/SYSTEM can change.
if ($folder -ieq [IO.Path]::GetFullPath((Join-Path $env:ProgramData 'APEX\StackingPlan'))) {
    $acl = [Security.AccessControl.DirectorySecurity]::new(); $acl.SetAccessRuleProtection($true,$false)
    foreach ($sid in @('S-1-5-18','S-1-5-32-544')) { $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')) }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'), 'ReadAndExecute', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    Set-Acl -LiteralPath $folder -AclObject $acl
}
$temporary = Join-Path $folder ('settings-'+[guid]::NewGuid().ToString('N')+'.tmp')
$backup = $null
try {
    $configuration.Save($temporary)
    if (Test-Path -LiteralPath $destinationPath) {
        if (!$ReplaceExisting) { throw 'Settings appeared during import. No settings were replaced.' }
        $backup = $destinationPath+'.'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N')+'.bak'
        [IO.File]::Replace($temporary,$destinationPath,$backup)
    } else { [IO.File]::Move($temporary,$destinationPath) }
} finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
[pscustomobject]@{ SettingsPath=$destinationPath; BackupPath=$backup; PlcEnabled=$false }
