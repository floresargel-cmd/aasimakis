[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackagePath)
$ErrorActionPreference='Stop'
$installer=New-Object -ComObject WindowsInstaller.Installer
$database=$installer.OpenDatabase((Resolve-Path -LiteralPath $PackagePath).Path,0)
function Get-MsiRows([string]$Sql,[int]$Columns) {
    $view=$database.OpenView($Sql)
    try { [void]$view.Execute(); while($record=$view.Fetch()) { $row=@(); for($column=1;$column -le $Columns;$column++) { $row+= $record.StringData($column) }; ,$row } }
    finally { [void]$view.Close() }
}
function Assert-Package([bool]$Condition,[string]$Message) { if(!$Condition) { throw $Message } }
try {
    $properties=@{}; Get-MsiRows 'SELECT `Property`,`Value` FROM `Property`' 2 | ForEach-Object { $properties[$_[0]]=$_[1] }
    Assert-Package ($properties['ProductVersion'] -eq '6.2.0') 'Wrong MSI version.'
    Assert-Package ($properties['ProductCode'] -eq '{68B99747-85CD-43B5-B053-9EC7E36609D1}') 'Wrong WPF product identity.'
    Assert-Package ($properties['UpgradeCode'] -eq '{B734DF12-18F0-46C9-A019-C7E74987516C}') 'Wrong WPF upgrade identity.'
    Assert-Package ($properties['ALLUSERS'] -eq '1') 'Installer must use per-machine scope.'
    $files=@(Get-MsiRows 'SELECT `FileName`,`Component_`,`Version` FROM `File`' 3)
    $names=@($files | ForEach-Object { ($_[0] -split '\|')[-1] })
    foreach($required in @('ApexStackPlan.Wpf.exe','ApexStackPlan.Wpf.exe.config','app.ini.example','README.md','Import-WpfSettings.ps1','Test-WpfDeployment.ps1','001_BasketReadyReceipts.sql','Wpf.Plc.example.ini')) { Assert-Package ($names -contains $required) ('Missing package file: '+$required) }
    Assert-Package ($names.Count -eq 8) 'Unexpected package payload. Review dependencies and production configuration exposure.'
    Assert-Package (@($files | Where-Object { $_[0] -match 'ApexStackPlan.Wpf.exe$' -and $_[2] -eq '6.2.0.0' }).Count -eq 1) 'Executable file version does not match the installer.'
    $shortcuts=@(Get-MsiRows 'SELECT `Directory_`,`Component_`,`Target`,`Arguments`,`WkDir` FROM `Shortcut`' 5)
    Assert-Package ($shortcuts.Count -eq 2) 'Start and Desktop shortcuts are required.'
    $exeComponent=($files | Where-Object { $_[0] -match 'ApexStackPlan.Wpf.exe$' })[1]
    foreach($shortcut in $shortcuts) { Assert-Package ($shortcut[1] -eq $exeComponent -and !$shortcut[3] -and $shortcut[4] -eq 'INSTALLFOLDER') 'Shortcut must target WPF with no runtime commands.' }
    Assert-Package (@($shortcuts | Where-Object { $_[0] -eq 'DesktopFolder' }).Count -eq 1 -and @($shortcuts | Where-Object { $_[0] -eq 'ProgramMenuFolder' }).Count -eq 1) 'Wrong shortcut locations.'
    $launch=@(Get-MsiRows 'SELECT `Condition`,`Description` FROM `LaunchCondition`' 2)
    Assert-Package (@($launch | Where-Object { $_[0] -match 'NETFRAMEWORKRELEASE.*528040' }).Count -eq 1) '.NET 4.8 minimum launch condition is missing.'
    Assert-Package (@($launch | Where-Object { $_[0] -match 'WIX_DOWNGRADE_DETECTED' }).Count -eq 1) 'Downgrade blocking is missing.'
    $upgrades=@(Get-MsiRows 'SELECT `UpgradeCode` FROM `Upgrade`' 1)
    Assert-Package ($upgrades.Count -gt 0 -and @($upgrades | Where-Object { $_[0] -ne $properties['UpgradeCode'] }).Count -eq 0) 'Upgrade must target WPF releases only.'
    $sequences=@(Get-MsiRows 'SELECT `Action` FROM `InstallExecuteSequence`' 1)
    Assert-Package (@($sequences | Where-Object { $_[0] -eq 'RemoveExistingProducts' }).Count -eq 1) 'WPF major-upgrade removal is missing.'
    $custom=@(Get-MsiRows 'SELECT `Action`,`Type` FROM `CustomAction`' 2)
    Assert-Package (@($custom | Where-Object { ([int]$_[1] -band 0x3F) -in @(2,5,6,18,21,22,34,37,38,50,53,54) }).Count -eq 0) 'Installer must not run executable/script custom actions.'
    [pscustomobject]@{ Package=[IO.Path]::GetFullPath($PackagePath); Version=$properties['ProductVersion']; Files=$names.Count; Shortcuts=$shortcuts.Count; Framework48Required=$true; WpfOnlyUpgrade=$true; PayloadValidation='PASS' }
} finally {
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) | Out-Null
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer) | Out-Null
}
