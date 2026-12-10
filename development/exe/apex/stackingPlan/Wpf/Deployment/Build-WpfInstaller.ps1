[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration='Release', [string]$VisualStudioDirectory, [switch]$SkipAppBuild)
$ErrorActionPreference='Stop'
function Get-BuildFileHash([string]$Path) {
    $stream=[IO.File]::OpenRead($Path); $sha=[Security.Cryptography.SHA256]::Create()
    try { [pscustomobject]@{ Algorithm='SHA256'; Hash=([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-',''); Path=$Path } }
    finally { $sha.Dispose(); $stream.Dispose() }
}
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$toolRoot = Join-Path $env:LOCALAPPDATA 'ApexStackPlan.BuildTools'
$archive = Join-Path $toolRoot 'wix.3.14.1.nupkg'
$tools = Join-Path $toolRoot 'wix.3.14.1\tools'
[IO.Directory]::CreateDirectory($toolRoot) | Out-Null
if (!(Test-Path -LiteralPath $archive)) {
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
    $client=[Net.WebClient]::new(); try { $client.DownloadFile('https://api.nuget.org/v3-flatcontainer/wix/3.14.1/wix.3.14.1.nupkg',$archive) } finally { $client.Dispose() }
}
if ((Get-BuildFileHash $archive).Hash -ne '15D50463C73DCE31FBEA5440AC33AF47E92D54D4188166D207E9E39577B8FE0F') { throw 'The pinned WiX build-tool package checksum does not match. No package was built.' }
if (!(Test-Path -LiteralPath (Join-Path $tools 'light.exe'))) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,(Split-Path $tools -Parent))
}
if (!$VisualStudioDirectory) {
    $vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $VisualStudioDirectory=(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1)
}
$msbuild=Join-Path $VisualStudioDirectory 'MSBuild\Current\Bin\MSBuild.exe'
if (!$SkipAppBuild) {
    & $msbuild (Join-Path $source 'Wpf\ApexStackPlan.Wpf.csproj') /t:Build ('/p:Configuration='+$Configuration) /p:Platform=x86 /p:BuildWpfInstaller=false /nologo /v:minimal
    if ($LASTEXITCODE -ne 0) { throw 'WPF application build failed.' }
}
$build = [IO.Path]::GetFullPath((Join-Path $source ('..\..\..\#builds\ApexStackPlan.Wpf\'+$Configuration)))
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $build 'ApexStackPlan.Wpf.exe')).FileVersion
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $build 'ApexStackPlan.Wpf.exe')).Version
if ($version -ne $assemblyVersion.ToString() -or $assemblyVersion.Revision -ne 0) { throw 'Application assembly and file versions must match and use a zero revision.' }
$productVersion = $assemblyVersion.ToString(3)
$output=Join-Path $source ('Installer\StackingPlanAppInstaller\'+$Configuration)
[IO.Directory]::CreateDirectory($output) | Out-Null
$object=Join-Path $output 'ApexStackPlan.Wpf.wixobj'
$msi=Join-Path $output 'ApexStackPlan.Wpf.msi'
& (Join-Path $tools 'candle.exe') -nologo -arch x86 -ext (Join-Path $tools 'WixUtilExtension.dll') ('-dBuildDirectory='+$build) ('-dSourceDirectory='+$source) ('-dProductVersion='+$productVersion) -out $object (Join-Path $source 'Installer\Wpf\Package.wxs')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
& (Join-Path $tools 'light.exe') -nologo -ext (Join-Path $tools 'WixUIExtension.dll') -ext (Join-Path $tools 'WixUtilExtension.dll') -out $msi $object
if ($LASTEXITCODE -ne 0) { throw 'Installer linking or Windows Installer validation failed.' }
& (Join-Path $PSScriptRoot 'Test-WpfInstaller.ps1') -PackagePath $msi -ExpectedVersion $productVersion
$bootstrapper=Join-Path ${env:ProgramFiles(x86)} 'Microsoft SDKs\ClickOnce Bootstrapper'
& $msbuild (Join-Path $PSScriptRoot 'Bootstrapper.proj') ('/p:PackageDirectory='+$output) ('/p:BootstrapperDirectory='+$bootstrapper) /nologo /v:minimal
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $output 'setup.exe'))) { throw '.NET prerequisite bootstrapper build failed.' }
$hashLines=@((Get-BuildFileHash $msi), (Get-BuildFileHash (Join-Path $output 'setup.exe'))) | ForEach-Object { $_.Hash+'  '+[IO.Path]::GetFileName($_.Path) }
[IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'), [string[]]$hashLines, [Text.UTF8Encoding]::new($false))
Get-BuildFileHash $msi | Format-List
