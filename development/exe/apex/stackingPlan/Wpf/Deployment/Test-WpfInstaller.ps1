[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackagePath, [string]$ExpectedVersion)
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
    $productVersion = $properties['ProductVersion']
    Assert-Package ($productVersion -match '^\d+\.\d+\.\d+$') 'Invalid MSI version.'
    if ($ExpectedVersion) { Assert-Package ($productVersion -eq $ExpectedVersion) 'Wrong MSI version.' }
    $productCode = [guid]::Empty
    Assert-Package ([guid]::TryParse($properties['ProductCode'], [ref]$productCode) -and $productCode -ne [guid]::Empty -and $properties['ProductCode'] -ne $properties['UpgradeCode']) 'Wrong WPF product identity.'
    Assert-Package ($properties['UpgradeCode'] -eq '{B734DF12-18F0-46C9-A019-C7E74987516C}') 'Wrong WPF upgrade identity.'
    Assert-Package ($properties['ALLUSERS'] -eq '1') 'Installer must use per-machine scope.'
    Assert-Package ($properties['PRESSNUMBER'] -eq '0' -and ($properties['SecureCustomProperties'] -split ';') -contains 'PRESSNUMBER') 'Machine selection must be explicit and reach the elevated installer.'
    $choices=@(Get-MsiRows 'SELECT `Property`,`Value`,`Text` FROM `ComboBox`' 3 | Where-Object { $_[0] -eq 'PRESSNUMBER' })
    Assert-Package ($choices.Count -eq 3 -and @($choices | Where-Object { $_[1] -eq '1' -and $_[2] -eq 'Press 1' }).Count -eq 1 -and @($choices | Where-Object { $_[1] -eq '2' -and $_[2] -eq 'Press 2' }).Count -eq 1) 'Press 1 and Press 2 must be available in the machine dialog.'
    $ui=@{}; Get-MsiRows 'SELECT `Action`,`Condition`,`Sequence` FROM `InstallUISequence`' 3 | ForEach-Object { $ui[$_[0]]=$_ }
    Assert-Package ($ui['PressMachineDlg'][1] -eq 'NOT Installed' -and [int]$ui['PressMachineDlg'][2] -gt [int]$ui['WelcomeEulaDlg'][2] -and [int]$ui['PressMachineDlg'][2] -lt [int]$ui['ProgressDlg'][2]) 'Machine selection must happen before installation starts.'
    $xml=@(Get-MsiRows 'SELECT `XmlFile`,`File`,`ElementPath`,`Name`,`Value`,`Component_` FROM `XmlFile`' 6)
    Assert-Package ($xml.Count -eq 1 -and $xml[0][0] -eq 'SetGlobalPressNumber' -and $xml[0][1] -eq '[#WpfConfig]' -and $xml[0][2] -eq "/configuration/appSettings/add[\[]@key='Runtime/GlobalPressNumber'[\]]" -and $xml[0][3] -eq 'value' -and $xml[0][4] -eq '[PRESSNUMBER]' -and $xml[0][5] -eq 'ApplicationConfig') 'Installed config must use the selected runtime press through a targeted XML update.'
    $registry=@(Get-MsiRows 'SELECT `Key`,`Name`,`Value`,`Component_` FROM `Registry`' 4)
    Assert-Package (@($registry | Where-Object { $_[0] -eq 'Software\APEX\StackingPlan.Wpf' -and $_[1] -eq 'GlobalPressNumber' -and $_[2] -eq '[PRESSNUMBER]' -and $_[3] -eq 'ApplicationConfig' }).Count -eq 1) 'Machine selection must be retained for repair.'
    $execute=@{}; Get-MsiRows 'SELECT `Action`,`Condition`,`Sequence` FROM `InstallExecuteSequence`' 3 | ForEach-Object { $execute[$_[0]]=$_ }
    Assert-Package ($execute.ContainsKey('RequirePressNumber') -and [int]$execute['RequirePressNumber'][2] -lt [int]$execute['InstallInitialize'][2] -and [int]$execute['SchedXmlFile'][2] -gt [int]$execute['InstallFiles'][2]) 'Validate the press before changes and update XML after files are installed.'
    $files=@(Get-MsiRows 'SELECT `FileName`,`Component_`,`Version` FROM `File`' 3)
    $names=@($files | ForEach-Object { ($_[0] -split '\|')[-1] })
    foreach($required in @('ApexStackPlan.Wpf.exe','ApexStackPlan.Wpf.exe.config','app.ini.example','README.md','Import-WpfSettings.ps1','Test-WpfDeployment.ps1','001_BasketReadyReceipts.sql','Wpf.Plc.example.ini')) { Assert-Package ($names -contains $required) ('Missing package file: '+$required) }
    Assert-Package ($names.Count -eq 8) 'Unexpected package payload. Review dependencies and production configuration exposure.'
    Assert-Package (@($files | Where-Object { $_[0] -match 'ApexStackPlan.Wpf.exe$' -and $_[2] -eq ($productVersion + '.0') }).Count -eq 1) 'Executable file version does not match the installer.'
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
    [pscustomobject]@{ Package=[IO.Path]::GetFullPath($PackagePath); Version=$properties['ProductVersion']; Files=$names.Count; Shortcuts=$shortcuts.Count; Framework48Required=$true; WpfOnlyUpgrade=$true; MachineSelection='Press 1 / Press 2'; ConfigPressUpdate=$true; PayloadValidation='PASS' }
} finally {
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) | Out-Null
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer) | Out-Null
}
