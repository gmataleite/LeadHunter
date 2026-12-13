<#
.SYNOPSIS
    Exporta os leads prontos de uma campanha para CSV local (UTF-8 com BOM, compatível com Excel).

.EXAMPLE
    .\scripts\export-csv.ps1 -Campaign "dentistas-abc"
.EXAMPLE
    .\scripts\export-csv.ps1 -Campaign "dentistas-abc" -Output "exports/minha-lista.csv"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Campaign,

    [string]$Output = "",
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $cliProject = Join-Path $repoRoot "src\LeadHunter.Cli\LeadHunter.Cli.csproj"
    $argsList = @("run", "--project", $cliProject)
    if ($NoBuild) {
        $argsList += "--no-build"
    }
    $argsList += @("--", "export-csv", "--campaign", $Campaign)
    if (-not [string]::IsNullOrWhiteSpace($Output)) {
        $argsList += @("--output", $Output)
    }

    & dotnet @argsList
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao exportar CSV para campanha '$Campaign'."
    }
}
finally {
    Pop-Location
}
