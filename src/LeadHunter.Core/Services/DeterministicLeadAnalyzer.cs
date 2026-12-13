using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeadHunter.Core.Configuration;
using LeadHunter.Core.Entities;
using LeadHunter.Core.Interfaces;
using LeadHunter.Core.Models;

namespace LeadHunter.Core.Services;

/// <summary>
/// Zero-AI, zero-cost deterministic lead analyzer.
/// Resolves niche validation, owner identification (with cross-source confidence),
/// and 5-star review praise extraction locally in under 1 ms per lead.
/// </summary>
public sealed partial class DeterministicLeadAnalyzer : ILeadAnalyzer
{
    private static readonly HashSet<string> InvalidOwnerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "clinica", "clínica", "consultorio", "consultório", "odontologia", "odonto",
        "advocacia", "escritorio", "escritório", "imobiliaria", "imobiliária", "imoveis", "imóveis",
        "academia", "studio", "estúdio", "equipe", "atendimento", "gerencia", "gerência",
        "direcao", "direção", "administracao", "administração", "suporte", "recepcao", "recepção",
        "central", "unidade", "matriz", "filial", "brasil", "paulista", "saude", "saúde",
        "sorriso", "dental", "pilates", "crossfit", "fitness", "ltda", "eireli", "me"
    };

    private static readonly HashSet<string> InvalidReviewerFirstNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "anonimo", "anônimo", "usuario", "usuário", "google", "cliente", "local", "guide"
    };

    public bool IsConfigured => true;
    public string ProviderName => "Deterministic";

    public Task<GeminiAnalysisResult> AnalyzeAsync(
        Lead lead,
        CampaignConfig config,
        CancellationToken cancellationToken = default)
    {
        var (fiveStarReviews, ownerResponses) = ExtractReviewsContext(lead.ReviewsJson);
        var isTargetNiche = EvaluateTargetNiche(lead, config, fiveStarReviews);

        var (ownerName, ownerConfidence, ownerSource) = ExtractOwner(lead, ownerResponses);
        var (reviewerFirstName, praisedService) = ExtractReviewPraise(fiveStarReviews, config.ServiceKeywords);

        var result = new GeminiAnalysisResult
        {
            IsTargetNiche = isTargetNiche,
            OwnerName = ownerName,
            OwnerConfidence = ownerConfidence,
            OwnerSource = ownerSource,
            ReviewerFirstName = reviewerFirstName,
            PraisedService = praisedService,
            InputTokens = 0,
            OutputTokens = 0,
            TotalTokens = 0,
            EstimatedCostUsd = 0m,
            HttpStatusCode = 200,
            ModelName = "deterministic-local"
        };

        return Task.FromResult(result);
    }

    public static bool EvaluateTargetNiche(
        Lead lead,
        CampaignConfig config,
        IReadOnlyList<ReviewSummary> reviews)
    {
        var leadTypes = ParsePlaceTypes(lead.PrimaryType, lead.PlaceTypes);

        // 1. Hard reject by ExcludedPlaceTypes
        if (config.ExcludedPlaceTypes.Count > 0 && leadTypes.Count > 0)
        {
            foreach (var excluded in config.ExcludedPlaceTypes)
            {
                if (!string.IsNullOrWhiteSpace(excluded) &&
                    leadTypes.Contains(excluded.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        // 2. Hard reject by ExcludeKeywords on DisplayName
        var normalizedName = RemoveDiacriticsLower(lead.DisplayName);
        foreach (var kw in config.ExcludeKeywords)
        {
            if (string.IsNullOrWhiteSpace(kw))
                continue;

            var normalizedKw = RemoveDiacriticsLower(kw);
            if (normalizedName.Contains(normalizedKw, StringComparison.Ordinal))
            {
                return false;
            }
        }

        // 3. Direct approval by AllowedPlaceTypes
        if (config.AllowedPlaceTypes.Count > 0 && leadTypes.Count > 0)
        {
            foreach (var allowed in config.AllowedPlaceTypes)
            {
                if (!string.IsNullOrWhiteSpace(allowed) &&
                    leadTypes.Contains(allowed.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        // 4. Keyword match across DisplayName, WebSnippetsJson and Reviews
        if (config.IncludeNicheKeywords.Count > 0)
        {
            var corpusBuilder = new StringBuilder();
            corpusBuilder.Append(lead.DisplayName).Append(' ');
            if (!string.IsNullOrWhiteSpace(lead.WebSnippetsJson))
                corpusBuilder.Append(lead.WebSnippetsJson).Append(' ');
            foreach (var r in reviews)
                corpusBuilder.Append(r.Text).Append(' ');

            var normalizedCorpus = RemoveDiacriticsLower(corpusBuilder.ToString());
            foreach (var kw in config.IncludeNicheKeywords)
            {
                if (string.IsNullOrWhiteSpace(kw))
                    continue;

                var normalizedKw = RemoveDiacriticsLower(kw);
                if (normalizedCorpus.Contains(normalizedKw, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            // Had explicit IncludeNicheKeywords / AllowedPlaceTypes and none matched
            return false;
        }

        // 5. If AllowedPlaceTypes was specified (without IncludeNicheKeywords) and leadTypes existed without match
        if (config.AllowedPlaceTypes.Count > 0 && leadTypes.Count > 0)
        {
            return false;
        }

        // Backward compatible default when campaign has no deterministic niche filters configured
        return true;
    }

    private static (string? OwnerName, string? OwnerConfidence, string? OwnerSource) ExtractOwner(
        Lead lead,
        IReadOnlyList<string> ownerResponses)
    {
        var candidates = new List<OwnerCandidate>();

        // Source 1: Official QSA from Receita Federal (BrasilAPI)
        if (!string.IsNullOrWhiteSpace(lead.CnpjOwnerName))
        {
            var cleanedQsa = FormatPersonName(lead.CnpjOwnerName);
            if (cleanedQsa is not null)
            {
                candidates.Add(new OwnerCandidate(
                    CanonicalKey(cleanedQsa),
                    cleanedQsa,
                    "Receita Federal (QSA)",
                    IsOfficialQsa: true));
            }
        }

        // Source 2: Business DisplayName (e.g. "Consultório Dr. João Silva")
        foreach (var found in ExtractPersonNamesFromText(lead.DisplayName, requireTitleOrLabel: true))
        {
            candidates.Add(new OwnerCandidate(
                CanonicalKey(found),
                found,
                "Nome da Empresa",
                IsOfficialQsa: false));
        }

        // Source 3: Google Maps Owner Responses
        foreach (var response in ownerResponses)
        {
            foreach (var found in ExtractPersonNamesFromOwnerResponse(response))
            {
                candidates.Add(new OwnerCandidate(
                    CanonicalKey(found),
                    found,
                    "Resposta Google Maps",
                    IsOfficialQsa: false));
            }
        }

        // Source 4: Web / Instagram Snippets
        if (!string.IsNullOrWhiteSpace(lead.WebSnippetsJson))
        {
            foreach (var found in ExtractPersonNamesFromText(lead.WebSnippetsJson, requireTitleOrLabel: true))
            {
                candidates.Add(new OwnerCandidate(
                    CanonicalKey(found),
                    found,
                    "Web / Instagram",
                    IsOfficialQsa: false));
            }
        }

        if (candidates.Count == 0)
            return (null, null, null);

        // Group candidates by canonical person key (matches "Dr. João Silva" with "JOAO SILVA")
        var grouped = candidates
            .GroupBy(c => c.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var distinctSources = g.Select(x => x.Source).Distinct(StringComparer.Ordinal).ToList();
                var hasQsa = g.Any(x => x.IsOfficialQsa);
                // Prefer titled version (Dr./Dra.) if present, otherwise longest formatted name
                var bestDisplay = g
                    .OrderByDescending(x => x.DisplayName.StartsWith("Dr", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => x.DisplayName.Length)
                    .First()
                    .DisplayName;

                var score = (hasQsa ? 10 : 0) + distinctSources.Count * 3;
                return new
                {
                    DisplayName = bestDisplay,
                    Sources = distinctSources,
                    HasQsa = hasQsa,
                    Score = score
                };
            })
            .OrderByDescending(x => x.Score)
            .First();

        var confidence = (grouped.HasQsa || grouped.Sources.Count >= 2) ? "Alta" : "Média";
        var sourceLabel = string.Join(" + ", grouped.Sources);

        return (grouped.DisplayName, confidence, sourceLabel);
    }

    private static IEnumerable<string> ExtractPersonNamesFromOwnerResponse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var titled in ExtractPersonNamesFromText(text, requireTitleOrLabel: true))
        {
            if (seen.Add(CanonicalKey(titled)))
                yield return titled;
        }

        foreach (Match match in SignatureRegex().Matches(text))
        {
            var candidate = CleanExtractedPersonName(match.Groups["name"].Value);
            if (candidate is not null && seen.Add(CanonicalKey(candidate)))
                yield return candidate;
        }
    }

    private static IEnumerable<string> ExtractPersonNamesFromText(string? text, bool requireTitleOrLabel)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in TitledNameRegex().Matches(text))
        {
            var title = NormalizeTitle(match.Groups["title"].Value);
            var rawName = match.Groups["name"].Value;
            var cleaned = CleanExtractedPersonName(rawName);
            if (cleaned is not null)
            {
                var full = $"{title} {cleaned}";
                if (seen.Add(CanonicalKey(full)))
                    yield return full;
            }
        }

        foreach (Match match in LabeledOwnerRegex().Matches(text))
        {
            var cleaned = CleanExtractedPersonName(match.Groups["name"].Value);
            if (cleaned is not null && seen.Add(CanonicalKey(cleaned)))
                yield return cleaned;
        }

        if (!requireTitleOrLabel)
        {
            var cleaned = CleanExtractedPersonName(text);
            if (cleaned is not null && seen.Add(CanonicalKey(cleaned)))
                yield return cleaned;
        }
    }

    private static (string? ReviewerFirstName, string? PraisedService) ExtractReviewPraise(
        IReadOnlyList<ReviewSummary> fiveStarReviews,
        IReadOnlyDictionary<string, string> serviceKeywords)
    {
        if (fiveStarReviews.Count == 0)
            return (null, null);

        // 1. First pass: find the most recent 5-star review that matches a configured service keyword
        if (serviceKeywords.Count > 0)
        {
            foreach (var review in fiveStarReviews)
            {
                var normalizedText = RemoveDiacriticsLower(review.Text);
                foreach (var kv in serviceKeywords)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                        continue;

                    var normalizedKeyword = RemoveDiacriticsLower(kv.Key);
                    if (normalizedText.Contains(normalizedKeyword, StringComparison.Ordinal))
                    {
                        var firstName = ExtractValidFirstName(review.Author);
                        return (firstName, TrimToMaxWords(kv.Value.Trim(), 3));
                    }
                }
            }
        }

        // 2. Fallback: most recent 5-star review with a valid author name and meaningful text (>= 25 chars)
        var fallbackReview = fiveStarReviews
            .FirstOrDefault(r => r.Text.Length >= 25 && ExtractValidFirstName(r.Author) is not null);

        if (fallbackReview is not null)
        {
            return (ExtractValidFirstName(fallbackReview.Author), "Atendimento");
        }

        return (null, null);
    }

    public static (List<ReviewSummary> FiveStarReviews, List<string> OwnerResponses) ExtractReviewsContext(string? reviewsJson)
    {
        var fiveStar = new List<ReviewSummary>();
        var ownerResponses = new List<string>();

        if (string.IsNullOrWhiteSpace(reviewsJson))
            return (fiveStar, ownerResponses);

        try
        {
            using var doc = JsonDocument.Parse(reviewsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (fiveStar, ownerResponses);

            foreach (var review in doc.RootElement.EnumerateArray())
            {
                if (review.ValueKind != JsonValueKind.Object)
                    continue;

                var rating = review.TryGetProperty("rating", out var ratingEl) && ratingEl.TryGetInt32(out var r)
                    ? r
                    : 0;

                var publishTime = review.TryGetProperty("publishTime", out var pubEl) && pubEl.ValueKind == JsonValueKind.String
                    ? pubEl.GetString()
                    : null;

                var author = "Anônimo";
                if (review.TryGetProperty("authorAttribution", out var attrEl)
                    && attrEl.ValueKind == JsonValueKind.Object
                    && attrEl.TryGetProperty("displayName", out var nameEl)
                    && nameEl.ValueKind == JsonValueKind.String)
                {
                    author = nameEl.GetString() ?? "Anônimo";
                }

                string? text = null;
                if (review.TryGetProperty("text", out var textObj)
                    && textObj.ValueKind == JsonValueKind.Object
                    && textObj.TryGetProperty("text", out var innerText)
                    && innerText.ValueKind == JsonValueKind.String)
                {
                    text = innerText.GetString();
                }
                else if (review.TryGetProperty("originalText", out var origObj)
                         && origObj.ValueKind == JsonValueKind.Object
                         && origObj.TryGetProperty("text", out var origText)
                         && origText.ValueKind == JsonValueKind.String)
                {
                    text = origText.GetString();
                }

                if (review.TryGetProperty("ownerResponse", out var ownerRespEl) && ownerRespEl.ValueKind == JsonValueKind.Object)
                {
                    if (ownerRespEl.TryGetProperty("text", out var respText) && respText.ValueKind == JsonValueKind.String)
                    {
                        var val = respText.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            ownerResponses.Add(val);
                    }
                }

                if (rating == 5 && !string.IsNullOrWhiteSpace(text))
                {
                    fiveStar.Add(new ReviewSummary(author, publishTime, text));
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed JSON safely
        }

        var ordered = fiveStar
            .OrderByDescending(r => r.PublishTime, StringComparer.Ordinal)
            .Take(5)
            .ToList();

        return (ordered, ownerResponses);
    }

    private static HashSet<string> ParsePlaceTypes(string? primaryType, string? placeTypes)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(primaryType))
            set.Add(primaryType.Trim());

        if (!string.IsNullOrWhiteSpace(placeTypes))
        {
            foreach (var part in placeTypes.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
                set.Add(part.Trim());
        }

        return set;
    }

    private static string? CleanExtractedPersonName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim().TrimEnd('.', ',', ';', ':', '-', '|', '!', '?');
        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(3)
            .ToList();

        // Trim trailing business/stop words that might follow a doctor's name
        while (tokens.Count > 0 && InvalidOwnerWords.Contains(tokens[^1]))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        if (tokens.Count == 0 || tokens[0].Length < 2)
            return null;

        if (InvalidOwnerWords.Contains(tokens[0]))
            return null;

        return string.Join(' ', tokens);
    }

    private static string? FormatPersonName(string raw)
    {
        var cleaned = raw.Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
            return null;

        var textInfo = CultureInfo.GetCultureInfo("pt-BR").TextInfo;
        var tokens = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(4)
            .Select(t =>
            {
                var lower = t.ToLowerInvariant();
                if (lower is "da" or "de" or "do" or "dos" or "das" or "e")
                    return lower;
                return textInfo.ToTitleCase(lower);
            })
            .ToList();

        return tokens.Count == 0 ? null : string.Join(' ', tokens);
    }

    private static string NormalizeTitle(string title)
    {
        var lower = title.Trim().TrimEnd('.').ToLowerInvariant();
        return lower switch
        {
            "dra" or "doutora" => "Dra.",
            _ => "Dr."
        };
    }

    private static string CanonicalKey(string name)
    {
        var noDiacritics = RemoveDiacriticsLower(name);
        noDiacritics = TitlePrefixStripRegex().Replace(noDiacritics, string.Empty);
        var parts = noDiacritics.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]} {parts[1]}" : (parts.FirstOrDefault() ?? string.Empty);
    }

    private static string? ExtractValidFirstName(string? author)
    {
        if (string.IsNullOrWhiteSpace(author))
            return null;

        var firstToken = author.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstToken) || firstToken.Length < 2)
            return null;

        if (!char.IsLetter(firstToken[0]))
            return null;

        if (InvalidReviewerFirstNames.Contains(firstToken))
            return null;

        return firstToken;
    }

    private static string TrimToMaxWords(string value, int maxWords)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= maxWords ? value : string.Join(' ', words.Take(maxWords));
    }

    private static string RemoveDiacriticsLower(string text) =>
        NameNormalizer.RemoveDiacritics(text).ToLowerInvariant();

    public sealed record ReviewSummary(string Author, string? PublishTime, string Text);

    private sealed record OwnerCandidate(string Key, string DisplayName, string Source, bool IsOfficialQsa);

    [GeneratedRegex(@"\b(?<title>Dra?\.?|Doutora?)\s+(?<name>[A-ZÀ-Ú][a-zà-ú]+(?:\s+(?:da|de|do|dos|das)\s+[A-ZÀ-Ú][a-zà-ú]+|\s+[A-ZÀ-Ú][a-zà-ú]+){0,2})")]
    private static partial Regex TitledNameRegex();

    [GeneratedRegex(@"(?:Respons[aá]vel(?:\s+t[eé]cnico)?|Propriet[aá]ri[oa]|S[oó]ci[oa](?:\s+administrador)?|Fundador(?:a)?|Diretor(?:a)?)\s*[:\-]\s*(?:Dra?\.?\s+)?(?<name>[A-ZÀ-Ú][a-zà-ú]+(?:\s+[A-ZÀ-Ú][a-zà-ú]+){1,2})", RegexOptions.IgnoreCase)]
    private static partial Regex LabeledOwnerRegex();

    [GeneratedRegex(@"(?:Atenciosamente|Att\.?|Abra[cç]os?|Gratid[aã]o|Cordialmente)\s*[,:\-]\s*(?:Dra?\.?\s+)?(?<name>[A-ZÀ-Ú][a-zà-ú]+(?:\s+[A-ZÀ-Ú][a-zà-ú]+){0,2})", RegexOptions.IgnoreCase)]
    private static partial Regex SignatureRegex();

    [GeneratedRegex(@"^(?:dra?\.?|doutora?)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePrefixStripRegex();
}
