<#
.SYNOPSIS
    Gera um arquivo JSON de campanha do LeadHunter a partir de um template de nicho + lista de cidades (100% sem IA).

.EXAMPLE
    .\scripts\new-campaign.ps1 -Name "advogados-abc" -Template "advogados" -Cities "Santo André SP","São Bernardo do Campo SP","Mauá SP"
.EXAMPLE
    .\scripts\new-campaign.ps1 -Name "academias-sp-sul" -Template "academias" -Cities "Moema São Paulo SP","Vila Mariana São Paulo SP" -TargetLeads 80 -MaxBudget 0.60 -IncludeReviews:$false
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Name,

    [Parameter(Mandatory = $true)]
    [ValidateSet("dentistas", "advogados", "imobiliarias", "academias")]
    [string]$Template,

    [Parameter(Mandatory = $true)]
    [string[]]$Cities,

    [int]$TargetLeads = 100,
    [int]$PreviewBatchSize = 5,
    [decimal]$MaxBudget = 0.80,
    [bool]$IncludeReviews = $true,
    [ValidateSet("Deterministic", "Hybrid", "Gemini")]
    [string]$AnalysisMode = "Deterministic",
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$templatePath = Join-Path $PSScriptRoot "templates\$Template.json"
if (-not (Test-Path $templatePath)) {
    throw "Template não encontrado: $templatePath"
}

$safeName = ($Name.Trim().ToLowerInvariant() -replace '[^a-z0-9\-_]', '-')
$campaignsDir = Join-Path $repoRoot "campaigns"
if (-not (Test-Path $campaignsDir)) {
    New-Item -ItemType Directory -Path $campaignsDir | Out-Null
}

$outputPath = Join-Path $campaignsDir "$safeName.json"
if ((Test-Path $outputPath) -and -not $Force) {
    throw "O arquivo '$outputPath' já existe. Use -Force para sobrescrever."
}

$rawTemplate = Get-Content -Path $templatePath -Raw -Encoding UTF8 | ConvertFrom-Json

$queries = New-Object System.Collections.Generic.List[string]
foreach ($city in $Cities) {
    $cleanCity = $city.Trim()
    if ([string]::IsNullOrWhiteSpace($cleanCity)) { continue }
    foreach ($pattern in $rawTemplate.QueryPatterns) {
        $queries.Add(($pattern -replace '\{city\}', $cleanCity))
    }
}

$campaignObject = [ordered]@{
    CampaignName         = $safeName
    NicheDescription     = $rawTemplate.NicheDescription
    AnalysisMode         = $AnalysisMode
    IncludeReviews       = $IncludeReviews
    SearchQueries        = $queries
    AllowedPlaceTypes    = $rawTemplate.AllowedPlaceTypes
    ExcludedPlaceTypes   = $rawTemplate.ExcludedPlaceTypes
    IncludeNicheKeywords = $rawTemplate.IncludeNicheKeywords
    ExcludeKeywords      = $rawTemplate.ExcludeKeywords
    ServiceKeywords      = $rawTemplate.ServiceKeywords
    MaxFranchiseBranches = $rawTemplate.MaxFranchiseBranches
    Filters              = $rawTemplate.Filters
    Limits               = [ordered]@{
        TargetValidLeads = $TargetLeads
        PreviewBatchSize = $PreviewBatchSize
        MaxBudgetUsd     = [double]$MaxBudget
    }
}

$json = $campaignObject | ConvertTo-Json -Depth 10
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outputPath, $json, $utf8NoBom)

Write-Host "Campanha gerada com sucesso (0 créditos de IA):" -ForegroundColor Green
Write-Host "  Arquivo:  $outputPath" -ForegroundColor Cyan
Write-Host "  Template: $Template | Modo: $AnalysisMode | Reviews: $IncludeReviews"
Write-Host "  Queries:  $($queries.Count) ($($Cities.Count) cidade(s))"
Write-Host ""
Write-Host "Próximo passo (preview):" -ForegroundColor Yellow
Write-Host "  .\scripts\run-campaign.ps1 -Config `"campaigns/$safeName.json`" -Mode preview"
