<#
.SYNOPSIS
    Executa uma campanha do LeadHunter em modo 100% determinístico ($0 IA), salvando log em logs/ e exportando CSV opcionalmente.

.EXAMPLE
    .\scripts\run-campaign.ps1 -Config "campaigns/dentistas-abc.json" -Mode preview
.EXAMPLE
    .\scripts\run-campaign.ps1 -Config "campaigns/advogados-abc.json" -Mode run -ExportCsv
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Config,

    [ValidateSet("preview", "run", "resume")]
    [string]$Mode = "run",

    [ValidateSet("deterministic", "hybrid", "gemini")]
    [string]$AnalysisMode = "deterministic",

    [switch]$ExportCsv,
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $resolvedConfig = Resolve-Path $Config
    $configJson = Get-Content -Path $resolvedConfig -Raw -Encoding UTF8 | ConvertFrom-Json
    $campaignName = $configJson.CampaignName

    $logsDir = Join-Path $repoRoot "logs"
    if (-not (Test-Path $logsDir)) {
        New-Item -ItemType Directory -Path $logsDir | Out-Null
    }

    $timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $logFile = Join-Path $logsDir "$campaignName-$Mode-$timestamp.log"

    Write-Host "[LeadHunter] Executando '$campaignName' ($Mode | análise: $AnalysisMode)..." -ForegroundColor Cyan
    Write-Host "[LeadHunter] Log: $logFile" -ForegroundColor DarkGray

    $cliProject = Join-Path $repoRoot "src\LeadHunter.Cli\LeadHunter.Cli.csproj"
    $dotnetArgs = @("run", "--project", $cliProject)
    if ($NoBuild) {
        $dotnetArgs += "--no-build"
    }
    $dotnetArgs += @("--", $Mode, "--config", $resolvedConfig.Path, "--analysis-mode", $AnalysisMode)

    & dotnet @dotnetArgs 2>&1 | Tee-Object -FilePath $logFile
    if ($LASTEXITCODE -ne 0) {
        throw "LeadHunter finalizou com código de saída $LASTEXITCODE. Verifique $logFile."
    }

    if ($ExportCsv) {
        Write-Host "[LeadHunter] Exportando CSV local..." -ForegroundColor Cyan
        & (Join-Path $PSScriptRoot "export-csv.ps1") -Campaign $campaignName -NoBuild
    }
}
finally {
    Pop-Location
}
