using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using LeadHunter.Core.Interfaces;
using LeadHunter.Core.Models;

namespace LeadHunter.Infrastructure.Enrichment;

/// <summary>
/// Free Brazilian CNPJ lookup via BrasilAPI (https://brasilapi.com.br/api/cnpj/v1/{cnpj}).
/// Extracts the managing partner (QSA) from Receita Federal data with zero AI cost.
/// </summary>
public sealed class BrasilApiCnpjEnricher : ICnpjEnricher
{
    private const string BaseUrl = "https://brasilapi.com.br/api/cnpj/v1/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly ConcurrentDictionary<string, CnpjLookupResult> Cache = new(StringComparer.Ordinal);
    private readonly HttpClient _httpClient;

    public BrasilApiCnpjEnricher(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<CnpjLookupResult> LookupAsync(
        string cnpj,
        CancellationToken cancellationToken = default)
    {
        var digits = new string(cnpj.Where(char.IsDigit).ToArray());
        if (digits.Length != 14)
        {
            return new CnpjLookupResult { Found = false, Cnpj = cnpj };
        }

        if (Cache.TryGetValue(digits, out var cached))
        {
            return cached;
        }

        try
        {
            using var response = await _httpClient.GetAsync($"{BaseUrl}{digits}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var notFound = new CnpjLookupResult { Found = false, Cnpj = cnpj };
                if ((int)response.StatusCode == 404)
                {
                    Cache[digits] = notFound;
                }
                return notFound;
            }

            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = ParseBrasilApiJson(cnpj, rawBody);
            Cache[digits] = result;
            return result;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new CnpjLookupResult { Found = false, Cnpj = cnpj };
        }
    }

    public static CnpjLookupResult ParseBrasilApiJson(string formattedCnpj, string rawJson)
    {
        try
        {
            var dto = JsonSerializer.Deserialize<BrasilApiCnpjDto>(rawJson, JsonOptions);
            if (dto is null)
                return new CnpjLookupResult { Found = false, Cnpj = formattedCnpj };

            var primaryPartner = SelectPrimaryPartner(dto.Qsa);

            return new CnpjLookupResult
            {
                Found = true,
                Cnpj = formattedCnpj,
                RazaoSocial = dto.RazaoSocial,
                NomeFantasia = dto.NomeFantasia,
                PrimaryOwnerName = primaryPartner?.NomeSocio?.Trim(),
                PrimaryOwnerQualification = primaryPartner?.QualificacaoSocio?.Trim()
            };
        }
        catch (JsonException)
        {
            return new CnpjLookupResult { Found = false, Cnpj = formattedCnpj };
        }
    }

    private static QsaMemberDto? SelectPrimaryPartner(List<QsaMemberDto>? qsa)
    {
        if (qsa is null || qsa.Count == 0)
            return null;

        var validMembers = qsa
            .Where(m => !string.IsNullOrWhiteSpace(m.NomeSocio))
            .ToList();

        if (validMembers.Count == 0)
            return null;

        // Prioritize managing partners (Sócio-Administrador / Administrador / Titular / Empresário)
        return validMembers
            .OrderByDescending(m => ScoreQualification(m.QualificacaoSocio))
            .First();
    }

    private static int ScoreQualification(string? qualification)
    {
        if (string.IsNullOrWhiteSpace(qualification))
            return 0;

        var q = qualification.ToLowerInvariant();
        if (q.Contains("administrador")) return 10;
        if (q.Contains("titular") || q.Contains("empres")) return 9;
        if (q.Contains("diretor") || q.Contains("presidente")) return 8;
        if (q.Contains("sócio") || q.Contains("socio")) return 5;
        return 1;
    }

    private sealed class BrasilApiCnpjDto
    {
        [JsonPropertyName("razao_social")]
        public string? RazaoSocial { get; init; }

        [JsonPropertyName("nome_fantasia")]
        public string? NomeFantasia { get; init; }

        [JsonPropertyName("qsa")]
        public List<QsaMemberDto>? Qsa { get; init; }
    }

    private sealed class QsaMemberDto
    {
        [JsonPropertyName("nome_socio")]
        public string? NomeSocio { get; init; }

        [JsonPropertyName("qualificacao_socio")]
        public string? QualificacaoSocio { get; init; }
    }
}
