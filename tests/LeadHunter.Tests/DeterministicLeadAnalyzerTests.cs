using LeadHunter.Core.Configuration;
using LeadHunter.Core.Entities;
using LeadHunter.Core.Services;
using Xunit;

namespace LeadHunter.Tests;

public sealed class DeterministicLeadAnalyzerTests
{
    private readonly DeterministicLeadAnalyzer _analyzer = new();

    private static CampaignConfig CreateDentistConfig() => new()
    {
        CampaignName = "dentistas-test",
        NicheDescription = "Clínicas odontológicas",
        AllowedPlaceTypes = ["dentist", "dental_clinic"],
        ExcludedPlaceTypes = ["veterinary_care", "hospital"],
        IncludeNicheKeywords = ["odont", "dentist", "dental", "sorriso"],
        ExcludeKeywords = ["Veterinár", "Hospital"],
        ServiceKeywords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["clareamento"] = "Clareamento dental",
            ["implante"] = "Implante dentário",
            ["canal"] = "Tratamento de canal"
        }
    };

    [Fact]
    public async Task AnalyzeAsync_ApprovesTargetNiche_ByAllowedPlaceType()
    {
        var lead = new Lead
        {
            DisplayName = "Clínica Sorriso Novo",
            PrimaryType = "dentist",
            PlaceTypes = "dentist,health"
        };

        var result = await _analyzer.AnalyzeAsync(lead, CreateDentistConfig());

        Assert.True(result.IsTargetNiche);
        Assert.Equal(0, result.TotalTokens);
        Assert.Equal(0m, result.EstimatedCostUsd);
    }

    [Fact]
    public async Task AnalyzeAsync_RejectsLead_WhenExcludedPlaceTypePresent()
    {
        var lead = new Lead
        {
            DisplayName = "Clínica Sorriso Pet",
            PrimaryType = "veterinary_care",
            PlaceTypes = "veterinary_care"
        };

        var result = await _analyzer.AnalyzeAsync(lead, CreateDentistConfig());

        Assert.False(result.IsTargetNiche);
    }

    [Fact]
    public async Task AnalyzeAsync_ExtractsOwnerWithHighConfidence_WhenConfirmedAcrossTwoSources()
    {
        var reviewsJson = """
        [
          {
            "rating": 5,
            "publishTime": "2026-10-01T12:00:00Z",
            "authorAttribution": { "displayName": "Mariana Oliveira" },
            "text": { "text": "Fiz clareamento e ficou incrível! Recomendo muito." },
            "ownerResponse": { "text": "Muito obrigado Mariana! Atenciosamente, Dr. João Silva" }
          }
        ]
        """;

        var lead = new Lead
        {
            DisplayName = "Consultório Dr. João Silva",
            PrimaryType = "dentist",
            ReviewsJson = reviewsJson
        };

        var result = await _analyzer.AnalyzeAsync(lead, CreateDentistConfig());

        Assert.True(result.IsTargetNiche);
        Assert.Equal("Dr. João Silva", result.OwnerName);
        Assert.Equal("Alta", result.OwnerConfidence);
        Assert.Contains("Nome da Empresa", result.OwnerSource);
        Assert.Contains("Resposta Google Maps", result.OwnerSource);
        Assert.Equal("Mariana", result.ReviewerFirstName);
        Assert.Equal("Clareamento dental", result.PraisedService);
    }

    [Fact]
    public async Task AnalyzeAsync_UsesReceitaFederalQsa_WithHighConfidence()
    {
        var lead = new Lead
        {
            DisplayName = "Odonto Vida",
            PrimaryType = "dental_clinic",
            Cnpj = "11.222.333/0001-81",
            CnpjOwnerName = "CARLOS ALBERTO PEREIRA"
        };

        var result = await _analyzer.AnalyzeAsync(lead, CreateDentistConfig());

        Assert.Equal("Carlos Alberto Pereira", result.OwnerName);
        Assert.Equal("Alta", result.OwnerConfidence);
        Assert.Equal("Receita Federal (QSA)", result.OwnerSource);
    }

    [Fact]
    public async Task AnalyzeAsync_PicksMostRecentFiveStarReview_MatchingServiceKeyword()
    {
        var reviewsJson = """
        [
          {
            "rating": 5,
            "publishTime": "2026-11-10T10:00:00Z",
            "authorAttribution": { "displayName": "Pedro Santos" },
            "text": { "text": "Excelente lugar!" }
          },
          {
            "rating": 5,
            "publishTime": "2026-11-05T10:00:00Z",
            "authorAttribution": { "displayName": "Fernanda Lima" },
            "text": { "text": "Fiz meu implante aqui e o resultado superou todas as expectativas." }
          }
        ]
        """;

        var lead = new Lead
        {
            DisplayName = "Clínica Odontológica Central",
            PrimaryType = "dentist",
            ReviewsJson = reviewsJson
        };

        var result = await _analyzer.AnalyzeAsync(lead, CreateDentistConfig());

        Assert.Equal("Fernanda", result.ReviewerFirstName);
        Assert.Equal("Implante dentário", result.PraisedService);
    }
}
