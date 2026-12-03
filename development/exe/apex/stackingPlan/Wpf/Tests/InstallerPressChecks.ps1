[CmdletBinding()]
param([string]$WixToolDirectory = (Join-Path $env:LOCALAPPDATA 'ApexStackPlan.BuildTools\wix.3.14.1\tools'))
$ErrorActionPreference='Stop'
$source=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$fixture=Join-Path $env:LOCALAPPDATA ('ApexInstallerPressChecks_'+[guid]::NewGuid().ToString('N'))
$target=Join-Path $fixture 'installed'
$registryKey='Software\APEX\InstallerPressChecks\'+[guid]::NewGuid().ToString('N')
$installed=$false
$completed=$false
$productCode='{'+[guid]::NewGuid().ToString().ToUpperInvariant()+'}'
[IO.Directory]::CreateDirectory($fixture) | Out-Null
function Assert-Check([bool]$Condition,[string]$Message) { if (!$Condition) { throw $Message } }
function Invoke-FixtureMsi([string]$Operation,[string]$Press,[string]$Report) {
    $repair=$Operation -eq '/repair'
    if ($repair) { $Operation='/i' }
    $arguments=@($Operation,('"'+(Join-Path $fixture 'fixture.msi')+'"'),'/qn','/norestart',('/l*v "'+(Join-Path $fixture $Report)+'"'))
    if ($repair) { $arguments+=@('REINSTALL=ALL','REINSTALLMODE=amus') }
    if ($Press) { $arguments+=('PRESSNUMBER='+$Press) }
    $process=Start-Process -FilePath (Join-Path $env:WINDIR 'System32\msiexec.exe') -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(60000)) { throw ('Fixture MSI timed out; inspect '+$fixture) }
    return $process.ExitCode
}
function Assert-InstalledPress([string]$Press) {
    [xml]$config=[IO.File]::ReadAllText((Join-Path $target 'ApexStackPlan.Wpf.exe.config'))
    Assert-Check ($config.SelectSingleNode("/configuration/appSettings/add[@key='Runtime/GlobalPressNumber']").value -eq $Press) ('Installed press did not equal '+$Press)
    Assert-Check ($config.SelectSingleNode("/configuration/appSettings/add[@key='Unrelated/Value']").value -eq 'Retain & verify') 'Press selection modified an unrelated setting.'
    Assert-Check ($config.configuration.startup.supportedRuntime.sku -eq '.NETFramework,Version=v4.8') 'Press selection modified the runtime configuration.'
}
try {
    # Reuse the actual config component and validation authoring, with no real application,
    # site settings, shortcuts, HKLM registry writes, or machine-wide registration.
    [xml]$package=Get-Content -LiteralPath (Join-Path $source 'Installer\Wpf\Package.wxs') -Raw
    $ns=[Xml.XmlNamespaceManager]::new($package.NameTable)
    $ns.AddNamespace('w','http://schemas.microsoft.com/wix/2006/wi')
    [xml]$test=@'
<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi" xmlns:util="http://schemas.microsoft.com/wix/UtilExtension">
  <Product Id="*" Name="APEX installer press configuration test" Language="1033" Version="1.0.0" Manufacturer="APEX Test" UpgradeCode="{F67F79BF-B08D-483E-B2FB-6785527F0471}">
    <Package InstallerVersion="500" Compressed="yes" InstallScope="perUser" InstallPrivileges="limited" />
    <MediaTemplate EmbedCab="yes" />
    <Property Id="PRESSNUMBER" Value="0" Secure="yes" />
    <Directory Id="TARGETDIR" Name="SourceDir"><Directory Id="LocalAppDataFolder"><Directory Id="TESTROOT" Name="fixture"><Directory Id="INSTALLFOLDER" Name="installed" /></Directory></Directory></Directory>
    <Feature Id="Complete" Level="1"><ComponentRef Id="ApplicationConfig" /></Feature>
  </Product>
</Wix>
'@
    $test.Wix.Product.SetAttribute('Id',$productCode)
    $component=$test.ImportNode($package.SelectSingleNode('//w:Component[@Id="ApplicationConfig"]',$ns),$true)
    $component.SetAttribute('Guid','{'+[guid]::NewGuid().ToString().ToUpperInvariant()+'}')
    $testNs=[Xml.XmlNamespaceManager]::new($test.NameTable); $testNs.AddNamespace('w','http://schemas.microsoft.com/wix/2006/wi')
    foreach ($registry in @($component.SelectNodes('w:RegistryValue',$testNs))) { $component.RemoveChild($registry) | Out-Null }
    $state=$test.CreateElement('RegistryKey',$test.DocumentElement.NamespaceURI)
    $state.SetAttribute('Root','HKCU'); $state.SetAttribute('Key',$registryKey); $state.SetAttribute('ForceDeleteOnUninstall','yes')
    $value=$test.CreateElement('RegistryValue',$test.DocumentElement.NamespaceURI)
    $value.SetAttribute('KeyPath','yes'); $value.SetAttribute('Name','GlobalPressNumber'); $value.SetAttribute('Type','string'); $value.SetAttribute('Value','[PRESSNUMBER]')
    $state.AppendChild($value) | Out-Null; $component.AppendChild($state) | Out-Null
    $stored=$test.ImportNode($package.SelectSingleNode('//w:Property[@Id="INSTALLEDPRESSNUMBER"]',$ns),$true)
    $search=$stored.SelectSingleNode('w:RegistrySearch',$testNs); $search.SetAttribute('Root','HKCU'); $search.SetAttribute('Key',$registryKey)
    $test.Wix.Product.AppendChild($stored) | Out-Null
    $test.Wix.Product.AppendChild($test.ImportNode($package.SelectSingleNode('//w:SetProperty[@Id="PRESSNUMBER"]',$ns),$true)) | Out-Null
    foreach ($directoryId in @('INSTALLFOLDER','TESTROOT')) {
        $remove=$test.CreateElement('RemoveFolder',$test.DocumentElement.NamespaceURI)
        $remove.SetAttribute('Id','Remove'+$directoryId); $remove.SetAttribute('Directory',$directoryId); $remove.SetAttribute('On','uninstall')
        $component.AppendChild($remove) | Out-Null
    }
    $file=$component.SelectSingleNode('w:File',$testNs)
    $file.SetAttribute('KeyPath','no')
    $file.SetAttribute('Source',(Join-Path $fixture 'fixture.config')); $file.SetAttribute('Name','ApexStackPlan.Wpf.exe.config')
    $test.SelectSingleNode('//w:Directory[@Id="INSTALLFOLDER"]',$testNs).AppendChild($component) | Out-Null
    $test.SelectSingleNode('//w:Directory[@Id="TESTROOT"]',$testNs).SetAttribute('Name',(Split-Path $fixture -Leaf))
    foreach ($xpath in @('//w:CustomAction[@Id="RequirePressNumber"]','//w:InstallExecuteSequence')) {
        $test.Wix.Product.AppendChild($test.ImportNode($package.SelectSingleNode($xpath,$ns),$true)) | Out-Null
    }
    $test.Save((Join-Path $fixture 'fixture.wxs'))
    [IO.File]::WriteAllText((Join-Path $fixture 'fixture.config'),'<configuration><appSettings><add key="Runtime/GlobalPressNumber" value="2"/><add key="Unrelated/Value" value="Retain &amp; verify"/></appSettings><startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup></configuration>')
    & (Join-Path $WixToolDirectory 'candle.exe') -nologo -arch x86 -ext (Join-Path $WixToolDirectory 'WixUtilExtension.dll') -out (Join-Path $fixture 'fixture.wixobj') (Join-Path $fixture 'fixture.wxs')
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed.' }
    & (Join-Path $WixToolDirectory 'light.exe') -nologo -ext (Join-Path $WixToolDirectory 'WixUtilExtension.dll') -out (Join-Path $fixture 'fixture.msi') (Join-Path $fixture 'fixture.wixobj')
    if ($LASTEXITCODE -ne 0) { throw 'Fixture linking/validation failed.' }
    Assert-Check ((Invoke-FixtureMsi '/i' '3' 'invalid.log') -eq 1603) 'Installer accepted a press outside 1 or 2.'
    Assert-Check (!(Test-Path -LiteralPath $target)) 'Invalid selection wrote files.'
    Assert-Check ((Invoke-FixtureMsi '/i' '' 'missing.log') -eq 1603) 'Installer accepted an unspecified press.'
    foreach ($press in @('1','2')) {
        $code=Invoke-FixtureMsi '/i' $press ('install-'+$press+'.log')
        Assert-Check ($code -eq 0) ('Fixture installation failed; code '+$code+'; inspect '+$fixture)
        $installed=$true
        Assert-InstalledPress $press
        Assert-Check ((Invoke-FixtureMsi '/famus' '' ('retained-repair-'+$press+'.log')) -eq 0) 'Repair did not restore the saved machine selection.'
        Assert-InstalledPress $press
        $other=if ($press -eq '1') { '2' } else { '1' }
        $repairCode=Invoke-FixtureMsi '/repair' $other ('repair-'+$press+'.log')
        Assert-Check ($repairCode -eq 0) ('Fixture repair failed; code '+$repairCode+'; inspect '+$fixture)
        Assert-InstalledPress $other
        Assert-Check ((Invoke-FixtureMsi '/x' '' ('uninstall-'+$press+'.log')) -eq 0) 'Fixture uninstall failed.'
        $installed=$false
    }
    $completed=$true
    Write-Output 'PASS: native MSI XML updates for Press 1 and Press 2, saved selection on repair, explicit press override, preservation of unrelated/runtime settings, invalid/missing selection rejection and uninstall. Only an isolated per-user sample configuration was installed; no production application or endpoints were used.'
}
finally {
    if ($installed) {
        $cleanupCode=Invoke-FixtureMsi '/x' '' 'cleanup.log'
        if ($cleanupCode -notin @(0,1605)) { throw ('Fixture cleanup failed; code '+$cleanupCode+'; inspect '+$fixture) }
    }
    $full=[IO.Path]::GetFullPath($fixture)
    if ((Split-Path $full -Parent).TrimEnd('\') -ine $env:LOCALAPPDATA.TrimEnd('\') -or !(Split-Path $full -Leaf).StartsWith('ApexInstallerPressChecks_')) { throw 'Unexpected installer fixture cleanup target.' }
    if ($completed -and (Test-Path -LiteralPath $full)) { Remove-Item -LiteralPath $full -Recurse -Force }
    elseif (!$completed) { Write-Output ('Fixture reports retained at '+$full) }
}
