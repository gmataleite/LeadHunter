using LeadHunter.Core.Entities;
using LeadHunter.Core.Services;
using LeadHunter.Infrastructure.Enrichment;
using LeadHunter.Infrastructure.Export;
using Xunit;

namespace LeadHunter.Tests;

public sealed class ZeroAiEnrichmentAndExportTests
{
    [Fact]
    public void WebDataExtractor_ValidatesCnpjCheckDigits()
    {
        // Valid CNPJ (11.222.333/0001-81)
        var valid = WebDataExtractor.TryNormalizeValidCnpj("11222333000181");
        Assert.Equal("11.222.333/0001-81", valid);

        // Invalid check digits
        var invalid = WebDataExtractor.TryNormalizeValidCnpj("11.222.333/0001-99");
        Assert.Null(invalid);

        // Repeated digits
        var repeated = WebDataExtractor.TryNormalizeValidCnpj("00.000.000/0000-00");
        Assert.Null(repeated);
    }

    [Fact]
    public void DirectPageEnricher_ExtractsWhatsAppInstagramAndCnpj_FromLinktreeHtml()
    {
        var html = """
        <html>
          <head><title>Clínica Exemplo</title></head>
          <body>
            <a href="https://wa.me/5511987654321">Agende pelo WhatsApp</a>
            <a href="https://www.instagram.com/clinica.exemplo/">Nosso Instagram</a>
            <footer>CNPJ: 11.222.333/0001-81 - Responsável técnico: Dra. Ana Costa</footer>
          </body>
        </html>
        """;

        var result = DirectPageEnricher.ParseHtml("https://linktr.ee/clinicaexemplo", html);

        Assert.True(result.Succeeded);
        Assert.Contains("+55 11 98765-4321", result.DiscoveredMobilePhones);
        Assert.Equal("@clinica.exemplo", result.InstagramHandle);
        Assert.Equal("11.222.333/0001-81", result.Cnpj);
    }

    [Fact]
    public void BrasilApiCnpjEnricher_SelectsManagingPartnerFromQsa()
    {
        var json = """
        {
          "razao_social": "CLINICA ODONTO EXEMPLO LTDA",
          "nome_fantasia": "ODONTO EXEMPLO",
          "qsa": [
            { "nome_socio": "MARIA INVESTIDORA", "qualificacao_socio": "Sócio" },
            { "nome_socio": "ROBERTO MENDES", "qualificacao_socio": "Sócio-Administrador" }
          ]
        }
        """;

        var result = BrasilApiCnpjEnricher.ParseBrasilApiJson("11.222.333/0001-81", json);

        Assert.True(result.Found);
        Assert.Equal("ROBERTO MENDES", result.PrimaryOwnerName);
        Assert.Equal("Sócio-Administrador", result.PrimaryOwnerQualification);
    }

    [Fact]
    public async Task CsvLeadExporter_Writes19ColumnsWithUtf8Bom()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"leadhunter-test-{Guid.NewGuid():N}.csv");
        try
        {
            var exporter = new CsvLeadExporter();
            var leads = new List<Lead>
            {
                new()
                {
                    DisplayName = "Clínica Sorriso, Ltda",
                    PrimaryPhone = "+55 11 99999-8888",
                    FormattedAddress = "Rua das Flores, 100 - Centro, Santo André - SP",
                    OwnerName = "Dr. João Silva",
                    OwnerConfidence = "Alta",
                    OwnerSource = "Receita Federal (QSA)",
                    InstagramHandle = "@clinicasorriso",
                    Cnpj = "11.222.333/0001-81",
                    Rating = 4.9,
                    UserRatingCount = 87,
                    ReviewerFirstName = "Mariana",
                    PraisedService = "Clareamento dental"
                }
            };

            var count = await exporter.ExportAsync(leads, tempFile);
            Assert.Equal(1, count);

            var bytes = await File.ReadAllBytesAsync(tempFile);
            // UTF-8 BOM check (EF BB BF)
            Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

            var lines = await File.ReadAllLinesAsync(tempFile);
            Assert.Equal(2, lines.Length);
            Assert.Contains("Nome do Contato", lines[0]);
            Assert.Contains("Serviço Elogiado", lines[0]);
            Assert.Contains("\"Clínica Sorriso, Ltda\"", lines[1]);
            Assert.Contains("11.222.333/0001-81", lines[1]);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}
