using DotNetBoost.MultiLingual.API;
using DotNetBoost.MultiLingual.Core;
using DotNetBoost.MultiLingual.Core.Interfaces;
using DotNetBoost.MultiLingual.Core.Models;
using DotNetBoost.MultiLingual.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetBoost.MultiLingual.UnitTests;

/// <summary>
/// <see cref="AcceptLanguageNegotiation"/> — the rule <c>UseMultiLingual()</c> applies, public for
/// code that negotiates without it. The middleware's own tests (ApiTests) run through the same rule.
/// </summary>
public sealed class AcceptLanguageNegotiationTests
{
    private static readonly IReadOnlyList<LanguageInfo> Languages =
    [
        new("en", "English", TextDirection.Ltr, IsDefault: true, IsActive: true),
        new("ar", "العربية", TextDirection.Rtl, IsDefault: false, IsActive: true),
        new("fr", "Français", TextDirection.Ltr, IsDefault: false, IsActive: true),
        new("pt-BR", "Português", TextDirection.Ltr, IsDefault: false, IsActive: true),
        new("de", "Deutsch", TextDirection.Ltr, IsDefault: false, IsActive: false)
    ];

    [Theory]
    [InlineData("ar", "ar")]                          // exact
    [InlineData("AR", "ar")]                          // case-insensitive
    [InlineData("ar;q=0.4, fr;q=0.8", "fr")]          // quality order, not header order
    [InlineData("fr, ar", "fr")]                      // equal qualities keep the header's order
    [InlineData("ar;q=0.5, fr;q=0.5", "ar")]          // ... explicit ones too
    [InlineData("fr-CA", "fr")]                       // no fr-CA: without the region
    [InlineData("pt-BR, pt", "pt-BR")]                // exact before bare
    [InlineData("fr-CA;q=0.9, pt-BR", "pt-BR")]       // a better exact match beats an earlier bare one
    [InlineData("pt", null)]                          // bare does not widen to a region
    [InlineData("de", null)]                          // inactive is skipped ...
    [InlineData("de, ar;q=0.1", "ar")]                // ... and the next entry tried
    [InlineData("*", null)]                           // "anything" selects nothing
    [InlineData("*, ar;q=0.1", "ar")]
    [InlineData("ar;q=0", null)]                      // q=0 is "not this"
    [InlineData("ar;q=0, fr;q=0.1", "fr")]
    [InlineData("xx", null)]                          // unknown
    [InlineData("", null)]
    [InlineData(null, null)]                          // no header
    public void Negotiate_PicksTheBestActiveMatch(string? header, string? expected)
    {
        Assert.Equal(expected, AcceptLanguageNegotiation.Negotiate(Request(header), Languages)?.Code);
    }

    [Theory]
    [InlineData("ar;q=abc")]
    [InlineData("ar;;;q=")]
    [InlineData(",,,;")]
    public void Negotiate_AMalformedHeader_SelectsNothing(string header)
    {
        Assert.Null(AcceptLanguageNegotiation.Negotiate(Request(header), Languages));
    }

    [Theory]
    [InlineData("fr-CA, ar;q=0.5", "fr")]
    [InlineData("de", "en")]          // inactive: the default
    [InlineData("xx, *", "en")]
    [InlineData(null, "en")]
    public async Task ResolveAsync_NegotiatesAgainstTheAccessor_ElseItsDefault(string? header, string expected)
    {
        await using var provider = await ProviderWithAsync(Languages);
        await using var scope    = provider.CreateAsyncScope();
        var languages = scope.ServiceProvider.GetRequiredService<IMultiLingualManager>().Languages;

        var resolved = await AcceptLanguageNegotiation.ResolveAsync(Request(header), languages);

        Assert.Equal(expected, resolved.Code);
    }

    [Fact]
    public async Task ResolveAsync_WithNoLanguages_Throws()
    {
        await using var provider = await ProviderWithAsync([]);
        await using var scope    = provider.CreateAsyncScope();
        var languages = scope.ServiceProvider.GetRequiredService<IMultiLingualManager>().Languages;

        await Assert.ThrowsAsync<NoLanguageConfiguredException>(() =>
            AcceptLanguageNegotiation.ResolveAsync(Request("en"), languages));
    }

    private static HttpRequest Request(string? acceptLanguage)
    {
        var http = new DefaultHttpContext();
        if (acceptLanguage is not null)
            http.Request.Headers.AcceptLanguage = acceptLanguage;
        return http.Request;
    }

    private static async Task<ServiceProvider> ProviderWithAsync(IReadOnlyList<LanguageInfo> languages)
    {
        // One store instance: the factories run once per scope.
        var translations = new InMemoryTranslationStore();
        var store        = new InMemoryLanguageStore();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMultiLingual()
            .UseCustomStores(_ => translations, _ => store)
            .Build();
        var provider = services.BuildServiceProvider();

        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<ILanguageManager>();
        foreach (var language in languages)
        {
            await manager.CreateAsync(new NewLanguage
            {
                Code      = language.Code,
                Name      = language.Name,
                IsDefault = language.IsDefault,
                IsActive  = language.IsActive
            });
        }

        return provider;
    }
}
