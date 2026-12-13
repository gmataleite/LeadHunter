using System.Globalization;
using System.Text;
using LeadHunter.Core.Entities;
using LeadHunter.Core.Interfaces;
using LeadHunter.Core.Services;

namespace LeadHunter.Infrastructure.Export;

/// <summary>
/// Exports ready leads to a local UTF-8 (with BOM) CSV file using the exact same
/// 19-column schema as Google Sheets (opens cleanly in Excel with Portuguese accents).
/// </summary>
public sealed class CsvLeadExporter : ICsvLeadExporter
{
    private static readonly string[] Headers =
    [
        "Nome do Contato",
        "Nome da Empresa",
        "Telefone Principal",
        "Telefone 2",
        "Endereço com Bairro",
        "Site",
        "Fonte do Contato",
        "Tag",
        "Dono",
        "Confiança do Dono",
        "Fonte do Dono",
        "Instagram",
        "CNPJ",
        "Nota Google",
        "Número de Avaliações",
        "Tem Site?",
        "Link do Google Maps",
        "Cliente da Avaliação",
        "Serviço Elogiado"
    ];

    public async Task<int> ExportAsync(
        IReadOnlyList<Lead> leads,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Headers.Select(EscapeCsv)));

        foreach (var lead in leads)
        {
            var fields = MapLeadToFields(lead);
            sb.AppendLine(string.Join(',', fields.Select(EscapeCsv)));
        }

        var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        await File.WriteAllTextAsync(fullPath, sb.ToString(), utf8WithBom, cancellationToken);
        return leads.Count;
    }

    private static string[] MapLeadToFields(Lead lead)
    {
        var hasTrustedOwner = !string.IsNullOrWhiteSpace(lead.OwnerName) &&
                              (string.Equals(lead.OwnerConfidence, "Alta", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(lead.OwnerConfidence, "Média", StringComparison.OrdinalIgnoreCase));

        var contactName = hasTrustedOwner ? lead.OwnerName! : lead.DisplayName;

        var hasWebsite = !string.IsNullOrWhiteSpace(lead.WebsiteUri);
        var isSocialOnly = hasWebsite && LeadClassifier.IsSocialOrLinkInBioUrl(lead.WebsiteUri!);

        var siteColumn = (!hasWebsite || isSocialOnly) ? string.Empty : lead.WebsiteUri!;
        var hasSiteLabel = !hasWebsite
            ? "Não"
            : (isSocialOnly ? "Só Instagram" : "Sim");

        var confidenceLabel = hasTrustedOwner ? (lead.OwnerConfidence ?? string.Empty) : string.Empty;

        return
        [
            contactName,
            lead.DisplayName,
            lead.PrimaryPhone ?? lead.MobilePhone ?? string.Empty,
            lead.SecondaryPhone ?? lead.LandlinePhone ?? string.Empty,
            lead.FormattedAddress ?? string.Empty,
            siteColumn,
            "Google Maps",
            "lista-maps",
            lead.OwnerName ?? string.Empty,
            confidenceLabel,
            lead.OwnerSource ?? string.Empty,
            lead.InstagramHandle ?? string.Empty,
            lead.Cnpj ?? string.Empty,
            lead.Rating?.ToString("0.0", CultureInfo.InvariantCulture) ?? string.Empty,
            lead.UserRatingCount?.ToString(CultureInfo.InvariantCulture) ?? "0",
            hasSiteLabel,
            lead.GoogleMapsUri ?? string.Empty,
            lead.ReviewerFirstName ?? string.Empty,
            lead.PraisedService ?? string.Empty
        ];
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
