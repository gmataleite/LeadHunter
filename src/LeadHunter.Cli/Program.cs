using System.CommandLine;
using System.Text.Json;
using dotenv.net;
using LeadHunter.Cli;
using LeadHunter.Core.Enums;
using LeadHunter.Core.Interfaces;
using LeadHunter.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

// Load .env from current working directory first, then probe parent directories from BaseDirectory
var cwdEnvPath = Path.Combine(Directory.GetCurrentDirectory(), ".env");
if (File.Exists(cwdEnvPath))
{
    DotEnv.Load(new DotEnvOptions(
        ignoreExceptions: true,
        envFilePaths: [cwdEnvPath]));
}
else
{
    DotEnv.Load(new DotEnvOptions(
        ignoreExceptions: true,
        probeForEnv: true,
        probeLevelsToSearch: 8));
}

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"), optional: true, reloadOnChange: false)
    .AddEnvironmentVariables()
    .Build();

var services = new ServiceCollection();
services.AddLeadHunterInfrastructure(configuration);

await using var serviceProvider = services.BuildServiceProvider();

// Apply automatic EF Core SQLite migrations on startup
await serviceProvider.InitializeDatabaseAsync();

var rootCommand = new RootCommand("LeadHunter — Prospecção B2B automatizada com controle rigoroso de custos de API");

var analysisModeOption = new Option<string?>(
    aliases: ["--analysis-mode", "-m"],
    description: "Modo de análise de leads: deterministic (padrão, $0 IA), hybrid ou gemini");

// 1. preview command
var previewConfigOption = new Option<string>(
    aliases: ["--config", "-c"],
    description: "Caminho do arquivo JSON da campanha (ex: campaigns/dentistas-abc.json)")
{
    IsRequired = true
};

var previewCommand = new Command("preview", "Executa um lote reduzido de validação (PreviewBatchSize) para inspecionar leads e custos.");
previewCommand.AddOption(previewConfigOption);
previewCommand.AddOption(analysisModeOption);
previewCommand.SetHandler(async (string configPath, string? modeRaw) =>
{
    await ExecuteProspectingAsync(serviceProvider, configPath, isPreview: true, isResume: false, ParseAnalysisMode(modeRaw));
}, previewConfigOption, analysisModeOption);

// 2. run command
var runConfigOption = new Option<string>(
    aliases: ["--config", "-c"],
    description: "Caminho do arquivo JSON da campanha (ex: campaigns/dentistas-abc.json)")
{
    IsRequired = true
};

var runCommand = new Command("run", "Executa a coleta completa respeitando TargetValidLeads e o Circuit Breaker de orçamento.");
runCommand.AddOption(runConfigOption);
runCommand.AddOption(analysisModeOption);
runCommand.SetHandler(async (string configPath, string? modeRaw) =>
{
    await ExecuteProspectingAsync(serviceProvider, configPath, isPreview: false, isResume: false, ParseAnalysisMode(modeRaw));
}, runConfigOption, analysisModeOption);

// 3. resume command
var resumeConfigOption = new Option<string?>(
    aliases: ["--config", "-c"],
    description: "Caminho do arquivo JSON da campanha (opcional se --campaign for informado)");

var resumeCampaignOption = new Option<string?>(
    aliases: ["--campaign", "-n"],
    description: "Nome da campanha salva no banco para retomar de onde parou");

var resumeCommand = new Command("resume", "Retoma uma campanha interrompida sem repetir queries concluídas nem pagar duas vezes pelo mesmo PlaceId.");
resumeCommand.AddOption(resumeConfigOption);
resumeCommand.AddOption(resumeCampaignOption);
resumeCommand.AddOption(analysisModeOption);
resumeCommand.SetHandler(async (string? configPath, string? campaignName, string? modeRaw) =>
{
    var resolvedConfigPath = configPath;

    if (string.IsNullOrWhiteSpace(resolvedConfigPath))
    {
        if (string.IsNullOrWhiteSpace(campaignName))
        {
            AnsiConsole.MarkupLine("[red]Erro:[/] Informe [cyan]--config <arquivo.json>[/] ou [cyan]--campaign <nome>[/].");
            Environment.ExitCode = 1;
            return;
        }

        using var scope = serviceProvider.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ILeadHunterRepository>();
        var campaign = await repo.GetCampaignByNameAsync(campaignName);

        if (campaign is null)
        {
            AnsiConsole.MarkupLine($"[red]Erro:[/] Campanha '{Markup.Escape(campaignName)}' não encontrada no banco de dados.");
            Environment.ExitCode = 1;
            return;
        }

        resolvedConfigPath = campaign.ConfigPath;
    }

    await ExecuteProspectingAsync(serviceProvider, resolvedConfigPath, isPreview: false, isResume: true, ParseAnalysisMode(modeRaw));
}, resumeConfigOption, resumeCampaignOption, analysisModeOption);

// 4. status command
var statusCampaignOption = new Option<string?>(
    aliases: ["--campaign", "-n"],
    description: "Filtra o status por uma campanha específica (opcional)");

var statusCommand = new Command("status", "Exibe o painel consolidado de leads por Tier, descartes e custos de API.");
statusCommand.AddOption(statusCampaignOption);
statusCommand.SetHandler(async (string? campaignName) =>
{
    ConsoleRenderer.RenderBanner();

    using var scope = serviceProvider.CreateScope();
    var repo = scope.ServiceProvider.GetRequiredService<ILeadHunterRepository>();
    var reports = await repo.GetStatusReportsAsync(campaignName);

    ConsoleRenderer.RenderStatusReports(reports);
}, statusCampaignOption);

// 5. export-csv command
var exportCampaignOption = new Option<string>(
    aliases: ["--campaign", "-n"],
    description: "Nome da campanha para exportar os leads válidos com celular confirmado")
{
    IsRequired = true
};

var exportOutputOption = new Option<string?>(
    aliases: ["--output", "-o"],
    description: "Caminho do arquivo CSV de saída (padrão: exports/<campanha>-<data>.csv)");

var exportCsvCommand = new Command("export-csv", "Exporta os leads prontos da campanha para um arquivo CSV local (UTF-8 com BOM).");
exportCsvCommand.AddOption(exportCampaignOption);
exportCsvCommand.AddOption(exportOutputOption);
exportCsvCommand.SetHandler(async (string campaignName, string? outputPath) =>
{
    using var scope = serviceProvider.CreateScope();
    var repo = scope.ServiceProvider.GetRequiredService<ILeadHunterRepository>();
    var exporter = scope.ServiceProvider.GetRequiredService<ICsvLeadExporter>();

    var campaign = await repo.GetCampaignByNameAsync(campaignName);
    if (campaign is null)
    {
        AnsiConsole.MarkupLine($"[red]Erro:[/] Campanha '{Markup.Escape(campaignName)}' não encontrada no banco de dados.");
        Environment.ExitCode = 1;
        return;
    }

    var leads = await repo.GetAllValidLeadsWithMobileAsync(campaign.Id);
    var resolvedOutput = string.IsNullOrWhiteSpace(outputPath)
        ? Path.Combine("exports", $"{campaign.Name}-{DateTime.Now:yyyyMMdd-HHmm}.csv")
        : outputPath;

    var count = await exporter.ExportAsync(leads, resolvedOutput);
    AnsiConsole.MarkupLine($"[bold green]CSV exportado com sucesso![/] {count} lead(s) gravado(s) em [cyan]{Markup.Escape(Path.GetFullPath(resolvedOutput))}[/]");
}, exportCampaignOption, exportOutputOption);

// 6. list-pending command (automation helper for scripts/resume-all.ps1)
var listPendingJsonOption = new Option<bool>(
    aliases: ["--json"],
    description: "Emite a saída em formato JSON para consumo por scripts de automação");

var listPendingCommand = new Command("list-pending", "Lista campanhas com queries incompletas ou leads pendentes de cota.");
listPendingCommand.AddOption(listPendingJsonOption);
listPendingCommand.SetHandler(async (bool asJson) =>
{
    using var scope = serviceProvider.CreateScope();
    var repo = scope.ServiceProvider.GetRequiredService<ILeadHunterRepository>();
    var pending = await repo.GetPendingCampaignsAsync();

    if (asJson)
    {
        var dto = pending.Select(c => new
        {
            c.Name,
            c.ConfigPath,
            Status = c.Status.ToString()
        });
        Console.WriteLine(JsonSerializer.Serialize(dto));
        return;
    }

    if (pending.Count == 0)
    {
        AnsiConsole.MarkupLine("[green]Nenhuma campanha pendente encontrada.[/]");
        return;
    }

    foreach (var c in pending)
    {
        AnsiConsole.MarkupLine($"- [bold]{Markup.Escape(c.Name)}[/] ({c.Status}) -> [grey]{Markup.Escape(c.ConfigPath)}[/]");
    }
}, listPendingJsonOption);

rootCommand.AddCommand(previewCommand);
rootCommand.AddCommand(runCommand);
rootCommand.AddCommand(resumeCommand);
rootCommand.AddCommand(statusCommand);
rootCommand.AddCommand(exportCsvCommand);
rootCommand.AddCommand(listPendingCommand);

return await rootCommand.InvokeAsync(args);

static AnalysisMode? ParseAnalysisMode(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw))
        return null;

    if (Enum.TryParse<AnalysisMode>(raw.Trim(), ignoreCase: true, out var parsed))
        return parsed;

    throw new ArgumentException(
        $"Modo de análise inválido: '{raw}'. Use 'deterministic', 'hybrid' ou 'gemini'.");
}

static async Task ExecuteProspectingAsync(
    IServiceProvider provider,
    string configPath,
    bool isPreview,
    bool isResume,
    AnalysisMode? analysisModeOverride)
{
    ConsoleRenderer.RenderBanner();

    try
    {
        using var scope = provider.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<ICampaignConfigLoader>();
        var service = scope.ServiceProvider.GetRequiredService<IProspectingService>();

        var config = await loader.LoadAsync(configPath);
        var fullConfigPath = Path.GetFullPath(configPath);
        var effectiveMode = config.ResolveAnalysisMode(analysisModeOverride);

        AnsiConsole.MarkupLine(
            $"[grey]Campanha:[/] [bold]{Markup.Escape(config.CampaignName)}[/]  |  " +
            $"[grey]Análise:[/] [cyan]{effectiveMode}[/]  |  " +
            $"[grey]Queries:[/] {config.SearchQueries.Count}  |  " +
            $"[grey]Teto:[/] [green]${config.Limits.MaxBudgetUsd:0.000}[/]");
        AnsiConsole.WriteLine();

        var summary = await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("cyan"))
            .StartAsync("Iniciando prospecção...", async ctx =>
            {
                return await service.ExecuteAsync(
                    config,
                    fullConfigPath,
                    isPreview,
                    isResume,
                    analysisModeOverride,
                    onStatusMessage: msg =>
                    {
                        ctx.Status(Markup.Escape(msg));
                        AnsiConsole.MarkupLine($"[grey]>[/] {Markup.Escape(msg)}");
                    });
            });

        ConsoleRenderer.RenderExecutionSummary(summary);
    }
    catch (Exception ex)
    {
        AnsiConsole.MarkupLine($"[bold red]Erro durante a execução:[/] {Markup.Escape(ex.Message)}");
        Environment.ExitCode = 1;
    }
}
