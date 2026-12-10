[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\Deployment\Set-BuildVersion.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('ApexVersionChecks_' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$versionPath = Join-Path $fixture 'Version.txt'
$assemblyInfo = Join-Path $fixture 'obj\BuildVersion.g.cs'
function Assert-Check([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
try {
    [IO.File]::WriteAllText($versionPath, '6.3.9')
    & $script -VersionPath $versionPath -AssemblyInfoPath $assemblyInfo | Out-Null
    Assert-Check ((Get-Content $versionPath -Raw).Trim() -eq '6.3.9') 'Debug changed the counter.'
    foreach ($expected in @('6.3.10', '6.3.11')) {
        & $script -VersionPath $versionPath -AssemblyInfoPath $assemblyInfo -Increment | Out-Null
        Assert-Check ((Get-Content $versionPath -Raw).Trim() -eq $expected) 'Release did not increment exactly once.'
        $generated = Get-Content $assemblyInfo -Raw
        Assert-Check ($generated.Contains('AssemblyVersion("' + $expected + '.0")') -and $generated.Contains('AssemblyFileVersion("' + $expected + '.0")')) 'Assembly and file versions differ.'
    }
    & $script -VersionPath $versionPath -AssemblyInfoPath $assemblyInfo | Out-Null
    Assert-Check ((Get-Content $versionPath -Raw).Trim() -eq '6.3.11') 'Debug after Release changed the counter.'
    foreach ($invalid in @('6.3.65535', '256.0.1', '6.256.1', 'invalid')) {
        [IO.File]::WriteAllText($versionPath, $invalid)
        $rejected = $false
        try { & $script -VersionPath $versionPath -AssemblyInfoPath $assemblyInfo -Increment | Out-Null } catch { $rejected = $true }
        Assert-Check ($rejected -and [IO.File]::ReadAllText($versionPath) -eq $invalid) 'Invalid/overflow version was not rejected without changing the counter.'
    }
    Write-Output 'PASS: consecutive Release increments, matching assembly/file versions, Debug preservation, invalid versions and MSI limits.'
} finally {
    $full = [IO.Path]::GetFullPath($fixture)
    if ([IO.Path]::GetDirectoryName($full).TrimEnd('\') -ine [IO.Path]::GetTempPath().TrimEnd('\') -or ![IO.Path]::GetFileName($full).StartsWith('ApexVersionChecks_')) { throw 'Unexpected version fixture cleanup target.' }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}
