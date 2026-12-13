using System.Net;
using System.Text.RegularExpressions;
using LeadHunter.Core.Interfaces;
using LeadHunter.Core.Models;
using LeadHunter.Core.Services;

namespace LeadHunter.Infrastructure.Enrichment;

/// <summary>
/// Free, zero-quota HTML enricher for Linktree/bio pages and simple websites.
/// Extracts WhatsApp links, Brazilian phone numbers, Instagram handles, and CNPJs directly.
/// </summary>
public sealed partial class DirectPageEnricher : IDirectPageEnricher
{
    private const int MaxBytesToRead = 512 * 1024; // 512 KB cap
    private readonly HttpClient _httpClient;

    public DirectPageEnricher(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<DirectPageEnrichmentResult> EnrichFromUrlAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        var normalizedUrl = NormalizeUrl(url);
        if (normalizedUrl is null)
        {
            return new DirectPageEnrichmentResult { Succeeded = false, UrlFetched = url };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, normalizedUrl);
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "pt-BR,pt;q=0.9,en;q=0.5");

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new DirectPageEnrichmentResult { Succeeded = false, UrlFetched = normalizedUrl };
            }

            var html = await ReadBoundedStringAsync(response.Content, MaxBytesToRead, cancellationToken);
            if (string.IsNullOrWhiteSpace(html))
            {
                return new DirectPageEnrichmentResult { Succeeded = false, UrlFetched = normalizedUrl };
            }

            return ParseHtml(normalizedUrl, html);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new DirectPageEnrichmentResult { Succeeded = false, UrlFetched = normalizedUrl };
        }
    }

    public static DirectPageEnrichmentResult ParseHtml(string urlFetched, string html)
    {
        var links = new List<string?> { urlFetched };
        foreach (Match match in UrlInHtmlRegex().Matches(html))
        {
            links.Add(WebUtility.HtmlDecode(match.Value));
        }

        var visibleText = StripHtmlToPlainText(html);
        var extracted = WebDataExtractor.ExtractFromTexts(links, [visibleText, html]);

        var compactSnippet = visibleText.Length > 600
            ? visibleText[..600]
            : visibleText;

        return new DirectPageEnrichmentResult
        {
            Succeeded = true,
            UrlFetched = urlFetched,
            InstagramHandle = extracted.InstagramHandle,
            InstagramUrl = extracted.InstagramUrl,
            DiscoveredMobilePhones = extracted.MobilePhones,
            DiscoveredLandlines = extracted.LandlinePhones,
            Cnpj = extracted.Cnpj,
            ExtractedTextSnippet = string.IsNullOrWhiteSpace(compactSnippet) ? null : compactSnippet
        };
    }

    private static async Task<string> ReadBoundedStringAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[Math.Min(16384, maxBytes)];
        using var ms = new MemoryStream();

        int totalRead = 0;
        while (totalRead < maxBytes)
        {
            var toRead = Math.Min(buffer.Length, maxBytes - totalRead);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read == 0) break;

            ms.Write(buffer, 0, read);
            totalRead += read;
        }

        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string? NormalizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.ToString()
            : null;
    }

    private static string StripHtmlToPlainText(string html)
    {
        var withoutScripts = ScriptStyleRegex().Replace(html, " ");
        var withoutTags = HtmlTagRegex().Replace(withoutScripts, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    [GeneratedRegex(@"https?://[^\s""'<>\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlInHtmlRegex();

    [GeneratedRegex(@"<(script|style|noscript)[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
