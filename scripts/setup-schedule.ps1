<#
.SYNOPSIS
    Registra uma tarefa diária no Agendador de Tarefas do Windows para executar scripts/resume-all.ps1 automaticamente.

.EXAMPLE
    .\scripts\setup-schedule.ps1 -Time "08:00"
.EXAMPLE
    .\scripts\setup-schedule.ps1 -Time "09:30" -ExportCsv
.EXAMPLE
    .\scripts\setup-schedule.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string]$TaskName = "LeadHunter-DailyResume",
    [string]$Time = "08:00",
    [switch]$ExportCsv,
    [switch]$Remove
)

$ErrorActionPreference = "Stop"

if ($Remove) {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Tarefa agendada '$TaskName' removida." -ForegroundColor Yellow
    return
}

$scriptPath = Join-Path $PSScriptRoot "resume-all.ps1"
if (-not (Test-Path $scriptPath)) {
    throw "Script não encontrado: $scriptPath"
}

$extraFlags = if ($ExportCsv) { " -ExportCsv" } else { "" }
$arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$scriptPath`"$extraFlags"

$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arguments -WorkingDirectory (Split-Path -Parent $PSScriptRoot)
$trigger = New-ScheduledTaskTrigger -Daily -At $Time
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable

Register-ScheduledTask `
    -TaskName $TaskName `
    -Action $action `
    -Trigger $trigger `
    -Settings $settings `
    -Description "Retoma diariamente as campanhas pendentes do LeadHunter em modo determinístico ($0 IA)." `
    -Force | Out-Null

Write-Host "Tarefa agendada '$TaskName' configurada com sucesso!" -ForegroundColor Green
Write-Host "  Horário diário: $Time" -ForegroundColor Cyan
Write-Host "  Comando:        powershell.exe $arguments"
Write-Host "  Para remover:   .\scripts\setup-schedule.ps1 -Remove"
