[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$SettingsSource,
    [string]$DestinationDirectory = (Join-Path $env:ProgramData 'APEX\StackingPlan'),
    [ValidateRange(1,2)][int]$Press,
    [switch]$ReplaceExisting
)
$ErrorActionPreference = 'Stop'
$sourcePath = (Resolve-Path -LiteralPath $SettingsSource).Path
$destinationPath = [IO.Path]::GetFullPath((Join-Path $DestinationDirectory 'app.ini'))
if ($sourcePath -eq $destinationPath) { throw 'Choose a separate source file; the installed settings are not an import source.' }
if ((Test-Path -LiteralPath $destinationPath) -and !$ReplaceExisting) { throw 'Settings already exist. Review them or use -ReplaceExisting to retain a backup and replace them.' }
$lines = [IO.File]::ReadAllLines($sourcePath)
$section = ''; $values = @{}; $output = [Collections.Generic.List[string]]::new(); $foundPlc = $false
foreach ($line in $lines) {
    $trimmed = $line.Trim()
    if ($trimmed -match '^\[([^\]]+)\]$') {
        $section = $Matches[1]; $output.Add($line)
        if ($section -ieq 'Wpf.Plc') { $foundPlc = $true; $output.Add('Enabled=false') }
        continue
    }
    if ($trimmed -match '^([^;#=]+)=(.*)$') {
        $key = $Matches[1].Trim(); $value = $Matches[2].Trim().Trim('"'); $values[($section+'/'+$key)] = $value
        if ($section -ieq 'Wpf.Plc' -and $key -ieq 'Enabled') { continue }
        if ($PSBoundParameters.ContainsKey('Press') -and (($section -ieq 'Runtime' -and $key -ieq 'GlobalPressNumber') -or ($section -ieq 'Wpf.Plc' -and $key -ieq 'Press'))) { continue }
    }
    $output.Add($line)
}
$profile = if ($values['Environment/UseLocalDb'] -in @('true','1')) { 'Database.Main.Local/' } else { 'Database.Main.Remote/' }
if ([string]::IsNullOrWhiteSpace($values[$profile+'Server']) -or [string]::IsNullOrWhiteSpace($values[$profile+'Database'])) { throw 'The selected main database profile needs a server and database. No settings were written.' }
if (!$foundPlc) { $output.Add(''); $output.Add('[Wpf.Plc]'); $output.Add('Enabled=false') }
if ($PSBoundParameters.ContainsKey('Press')) { $output.Add(''); $output.Add('[Runtime]'); $output.Add('GlobalPressNumber='+$Press); $output.Add('[Wpf.Plc]'); $output.Add('Press='+$Press) }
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
    [IO.File]::WriteAllLines($temporary, $output, [Text.UTF8Encoding]::new($false))
    if (Test-Path -LiteralPath $destinationPath) {
        if (!$ReplaceExisting) { throw 'Settings appeared during import. No settings were replaced.' }
        $backup = $destinationPath+'.'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N')+'.bak'
        [IO.File]::Replace($temporary,$destinationPath,$backup)
    } else { [IO.File]::Move($temporary,$destinationPath) }
} finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
[pscustomobject]@{ SettingsPath=$destinationPath; BackupPath=$backup; PlcEnabled=$false }
