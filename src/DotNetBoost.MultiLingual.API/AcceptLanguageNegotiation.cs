using DotNetBoost.MultiLingual.Core;
using DotNetBoost.MultiLingual.Core.Interfaces;
using DotNetBoost.MultiLingual.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace DotNetBoost.MultiLingual.API;

/// <summary>
/// The rule <c>UseMultiLingual()</c> picks a request's language by, for code that negotiates
/// without the middleware: a second copy of the library whose languages differ from the main
/// container's, or a route outside the pipeline branch the middleware runs in.
/// </summary>
public static class AcceptLanguageNegotiation
{
    /// <summary>
    /// The highest-quality <c>Accept-Language</c> entry that matches an ACTIVE language in
    /// <paramref name="languages"/> — the exact code first (<c>pt-BR</c>), then the code without
    /// its region (<c>pt</c>) — or <c>null</c>. Equal qualities keep the header's order; <c>*</c>
    /// and <c>q=0</c> entries never select a language, and a malformed header selects none.
    /// </summary>
    /// <param name="request">The request whose header is read.</param>
    /// <param name="languages">The languages to choose from; inactive ones are skipped.</param>
    public static LanguageInfo? Negotiate(HttpRequest request, IReadOnlyList<LanguageInfo> languages)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(languages);

        return Read(request, languages).Match;
    }

    /// <summary>
    /// <see cref="Negotiate"/> against <paramref name="languages"/>, else its default language.
    /// Served from that copy's in-memory language cache, so it is cheap enough for every request.
    /// </summary>
    /// <param name="request">The request whose header is read.</param>
    /// <param name="languages">The copy of the library whose languages are chosen from.</param>
    /// <param name="ct">Cancels the lookups.</param>
    /// <exception cref="NoLanguageConfiguredException">That copy has no languages yet.</exception>
    public static async Task<LanguageInfo> ResolveAsync(
        HttpRequest request, ILanguageAccessor languages, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(languages);

        // FindActiveAsync is the cached lookup; GetAllAsync would read the store every time.
        foreach (var code in Candidates(Parse(request).Codes))
        {
            if (await languages.FindActiveAsync(code, ct) is { } match)
                return match;
        }

        return await languages.GetDefaultAsync(ct);
    }

    /// <summary>
    /// The match, and whether falling back to the default still honours the request: it does when
    /// the caller named no specific language, or also accepted <c>*</c>. The middleware's form,
    /// which reports the flag on <c>ILanguageContext</c>.
    /// </summary>
    internal static (LanguageInfo? Match, bool Honoured) Read(HttpRequest request, IReadOnlyList<LanguageInfo> languages)
    {
        var header = Parse(request);

        foreach (var code in Candidates(header.Codes))
        {
            var match = languages.FirstOrDefault(l => l.IsActive && string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return (match, true);
        }

        return (null, header.Codes.Count == 0 || header.AcceptsAnything);
    }

    /// <summary>Each named entry exactly, then without its region, best quality first.</summary>
    private static IEnumerable<string> Candidates(IReadOnlyList<string> codes)
    {
        foreach (var code in codes)
        {
            yield return code;

            var separator = code.IndexOf('-', StringComparison.Ordinal);
            if (separator > 0)
                yield return code[..separator];
        }
    }

    /// <summary>
    /// The specific languages the header names, best quality first — <c>q=0</c> entries dropped,
    /// equal weights in the caller's order — and whether it accepts <c>*</c>. No header, or one
    /// that does not parse, names nothing.
    /// </summary>
    private static (IReadOnlyList<string> Codes, bool AcceptsAnything) Parse(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.AcceptLanguage, out var raw) || StringValues.IsNullOrEmpty(raw))
            return ([], false);

        if (!StringWithQualityHeaderValue.TryParseList(raw.OfType<string>().ToList(), out var parsed) || parsed is null)
            return ([], false);

        var codes           = new List<string>();
        var acceptsAnything = false;

        // OrderByDescending is stable, so equal weights keep the caller's order.
        var values = parsed
            .Where(v => v.Quality is null or > 0)
            .OrderByDescending(v => v.Quality ?? 1.0)
            .Select(v => v.Value.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value));

        foreach (var value in values)
        {
            if (value == "*")
                acceptsAnything = true;
            else
                codes.Add(value!);
        }

        return (codes, acceptsAnything);
    }
}
