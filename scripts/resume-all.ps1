<#
.SYNOPSIS
    Retoma automaticamente todas as campanhas pendentes/pausadas por cota em modo 100% determinístico ($0 IA).
    Ideal para rodar 1x por dia via Agendador de Tarefas do Windows.

.EXAMPLE
    .\scripts\resume-all.ps1
.EXAMPLE
    .\scripts\resume-all.ps1 -ExportCsv
#>
[CmdletBinding()]
param(
    [ValidateSet("deterministic", "hybrid", "gemini")]
    [string]$AnalysisMode = "deterministic",

    [switch]$ExportCsv
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    $logsDir = Join-Path $repoRoot "logs"
    if (-not (Test-Path $logsDir)) {
        New-Item -ItemType Directory -Path $logsDir | Out-Null
    }

    $timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $logFile = Join-Path $logsDir "resume-all-$timestamp.log"
    $cliProject = Join-Path $repoRoot "src\LeadHunter.Cli\LeadHunter.Cli.csproj"

    Write-Host "[LeadHunter] Compilando CLI..." -ForegroundColor DarkGray
    & dotnet build $cliProject --nologo -v quiet
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao compilar LeadHunter.Cli."
    }

    Write-Host "[LeadHunter] Buscando campanhas pendentes..." -ForegroundColor Cyan
    $pendingRaw = & dotnet run --project $cliProject --no-build -- list-pending --json
    if ($LASTEXITCODE -ne 0) {
        throw "Falha ao listar campanhas pendentes."
    }

    $pending = @()
    if (-not [string]::IsNullOrWhiteSpace($pendingRaw)) {
        $parsed = $pendingRaw | ConvertFrom-Json
        if ($parsed -is [System.Array]) {
            $pending = $parsed
        }
        elseif ($null -ne $parsed) {
            $pending = @($parsed)
        }
    }

    if ($pending.Count -eq 0) {
        $msg = "[LeadHunter] Nenhuma campanha pendente encontrada em $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')."
        Write-Host $msg -ForegroundColor Green
        Add-Content -Path $logFile -Value $msg
        return
    }

    Write-Host "[LeadHunter] $($pending.Count) campanha(s) pendente(s) encontrada(s)." -ForegroundColor Cyan

    foreach ($camp in $pending) {
        $name = $camp.Name
        Write-Host "--------------------------------------------------" -ForegroundColor DarkGray
        Write-Host "[LeadHunter] Retomando '$name' (análise: $AnalysisMode)..." -ForegroundColor Yellow

        & dotnet run --project $cliProject --no-build -- resume --campaign $name --analysis-mode $AnalysisMode 2>&1 |
            Tee-Object -FilePath $logFile -Append

        if ($ExportCsv) {
            & (Join-Path $PSScriptRoot "export-csv.ps1") -Campaign $name -NoBuild 2>&1 |
                Tee-Object -FilePath $logFile -Append
        }
    }

    Write-Host "[LeadHunter] Lote concluído. Log salvo em: $logFile" -ForegroundColor Green
}
finally {
    Pop-Location
}
