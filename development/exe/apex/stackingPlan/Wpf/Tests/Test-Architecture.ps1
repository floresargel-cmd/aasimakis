[CmdletBinding()]
param([string]$ProjectDirectory = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath $ProjectDirectory).Path
$rootPrefix = $projectRoot.TrimEnd('\') + '\'
$projectFile = Join-Path $projectRoot 'ApexStackPlan.Wpf.csproj'
[xml]$project = Get-Content -LiteralPath $projectFile -Raw

foreach ($item in @($project.Project.ItemGroup.Compile)) {
    if ($null -eq $item -or !$item.Include) { continue }
    $sourceFile = [IO.Path]::GetFullPath((Join-Path $projectRoot $item.Include))
    if (!$sourceFile.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $sourceFile -PathType Leaf)) {
        throw ('Invalid project source path: ' + $item.Include)
    }
}

$viewViolations = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'Presentation') -Recurse -File -Filter '*.cs' |
    Select-String -Pattern '\bnew\s+Sql(?:Connection|Command)\b|\.BeginTransaction\s*\(')
if ($viewViolations.Count -gt 0) {
    throw ('Presentation must call application services instead of SQL: ' + $viewViolations[0].Path + ':' + $viewViolations[0].LineNumber)
}

$domainViolations = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'Domain') -Recurse -File -Filter '*.cs' |
    Select-String -Pattern '^using\s+System\.Data\.SqlClient;|\bnew\s+Sql(?:Connection|Command)\b|\.BeginTransaction\s*\(')
if ($domainViolations.Count -gt 0) {
    throw ('Domain models must not access SQL: ' + $domainViolations[0].Path + ':' + $domainViolations[0].LineNumber)
}

$transactionFiles = @(Get-ChildItem -LiteralPath $projectRoot -Recurse -File -Filter '*.cs' |
    Where-Object { $_.FullName -notmatch '\\(?:Tests|obj|bin)\\' -and $_.Name -ne 'SqlUnitOfWork.cs' } |
    Select-String -Pattern '\.BeginTransaction\s*\(')
if ($transactionFiles.Count -gt 0) {
    throw ('SQL transaction ownership must remain centralized: ' + $transactionFiles[0].Path + ':' + $transactionFiles[0].LineNumber)
}

Write-Output 'Architecture boundaries: PASS'
