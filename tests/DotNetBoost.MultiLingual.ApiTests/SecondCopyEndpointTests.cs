using DotNetBoost.MultiLingual.API;
using DotNetBoost.MultiLingual.Core.Interfaces;
using DotNetBoost.MultiLingual.Core.Models;
using DotNetBoost.MultiLingual.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;

namespace DotNetBoost.MultiLingual.ApiTests;

/// <summary>
/// The language and translation routes of a second copy of the library — one built in an
/// <see cref="IServiceCollection"/> of the application's own, beside the main container's — mapped
/// through <c>RequestServices</c> and <c>Container</c>.
/// </summary>
public sealed class SecondCopyEndpointTests
{
    // ------------------------------------------------------------------ language routes

    [Fact]
    public async Task LanguageRoutes_ReadAndWriteTheSecondStore_AndNotTheMainOne()
    {
        await using var app = await TwoCopyApp.StartAsync();

        (await app.Client.PostAsJsonAsync("/api/admin/languages", new { code = "de", name = "Deutsch" })).EnsureSuccessStatusCode();
        (await app.Client.PostAsJsonAsync("/api/languages", new { code = "es", name = "Español" })).EnsureSuccessStatusCode();

        var second = await app.Client.GetFromJsonAsync<List<LanguageResponse>>("/api/admin/languages");
        var main   = await app.Client.GetFromJsonAsync<List<LanguageResponse>>("/api/languages");

        Assert.Equal(["fr", "de", "en"], second!.Select(l => l.Code));   // default first, then by code
        Assert.Equal(["en", "ar", "es"], main!.Select(l => l.Code));
        Assert.Equal(["de", "en", "fr"], app.SecondLanguages.GetAll().Select(l => l.Code).Order());
    }

    [Fact]
    public async Task LanguageRoutes_MapTheirProblems_AgainstTheSecondCopysLanguages()
    {
        await using var app = await TwoCopyApp.StartAsync();

        // "ar" exists in the main copy only.
        var response = await app.Client.GetAsync("/api/admin/languages/ar");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task MapPurge_False_MapsNoPurgeRoute_AndTheDefaultStillDoes()
    {
        await using var app = await TwoCopyApp.StartAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.DeleteAsync("/api/admin/languages/en/translations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Client.DeleteAsync("/api/languages/ar/translations")).StatusCode);
    }

    // ------------------------------------------------------------------ translation routes

    [Fact]
    public async Task TranslationRoutes_ServeTheSecondCopysExposedNames_AndWriteItsStore()
    {
        await using var app = await TwoCopyApp.StartAsync();

        var write = await app.Client.PutAsJsonAsync("/api/admin/translations/BrandingText/1", Body("fr", "DisplayName", "Bienvenue"));
        Assert.Equal(HttpStatusCode.NoContent, write.StatusCode);

        var stored = await app.Client.GetFromJsonAsync<TranslationsResponse>("/api/admin/translations/BrandingText/1");
        Assert.Equal("Bienvenue", stored!.Translations["fr"]["DisplayName"]);

        Assert.Equal("Bienvenue", app.SecondTranslations.All.Single().Value);
        Assert.Empty(app.MainTranslations.All);
    }

    [Fact]
    public async Task EachCopyMapsOnlyTheNamesItExposes()
    {
        await using var app = await TwoCopyApp.StartAsync();

        // The main copy exposes MediaFile; the second, BrandingText.
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.Client.PutAsJsonAsync("/api/admin/translations/MediaFile/1", Body("en", "AltText", "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.Client.PutAsJsonAsync("/api/translations/BrandingText/1", Body("en", "DisplayName", "x"))).StatusCode);

        (await app.Client.PutAsJsonAsync("/api/translations/MediaFile/1", Body("ar", "AltText", "كرسي"))).EnsureSuccessStatusCode();

        Assert.Equal("MediaFile", app.MainTranslations.All.Single().EntityName);
        Assert.Empty(app.SecondTranslations.All);
    }

    [Fact]
    public async Task ALanguageOnlyTheMainCopyHas_IsRefusedByTheSecondCopysWriteRoute()
    {
        await using var app = await TwoCopyApp.StartAsync();

        var response = await app.Client.PutAsJsonAsync("/api/admin/translations/BrandingText/1", Body("ar", "DisplayName", "x"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(app.SecondTranslations.All);
    }

    [Theory]
    [InlineData("fr", "fr", "Bienvenue")]   // only the second copy has fr; the main middleware fell back to en
    [InlineData("ar", "fr", "Bienvenue")]   // only the main copy has ar; the second copy's default
    [InlineData("en", "en", "Welcome")]
    public async Task ResolvedReads_NegotiateAgainstTheSecondCopysLanguages(string acceptLanguage, string expected, string value)
    {
        await using var app = await TwoCopyApp.StartAsync();
        (await app.Client.PutAsJsonAsync("/api/admin/translations/BrandingText/1", new
        {
            translations = new Dictionary<string, Dictionary<string, string?>>
            {
                ["fr"] = new() { ["DisplayName"] = "Bienvenue" },
                ["en"] = new() { ["DisplayName"] = "Welcome" }
            }
        })).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/admin/translations/BrandingText/1/resolved");
        request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);

        var response = await app.Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var resolved = await response.Content.ReadFromJsonAsync<ResolvedTranslationsResponse>();

        Assert.Equal(expected, resolved!.LanguageCode);
        Assert.Equal(value, resolved.Values["DisplayName"]);
        Assert.Equal(expected, Assert.Single(response.Content.Headers.ContentLanguage));
        Assert.Single(response.Headers.Vary, "Accept-Language");
    }

    [Fact]
    public async Task ResolveMany_NegotiatesAgainstTheSecondCopysLanguages()
    {
        await using var app = await TwoCopyApp.StartAsync();
        (await app.Client.PutAsJsonAsync("/api/admin/translations/BrandingText/1", Body("fr", "DisplayName", "Bienvenue"))).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/admin/translations/BrandingText/resolve")
        {
            Content = JsonContent.Create(new { entityIds = OneId })
        };
        request.Headers.TryAddWithoutValidation("Accept-Language", "fr-CA");

        var batch = await (await app.Client.SendAsync(request)).Content.ReadFromJsonAsync<ResolvedTranslationsBatchResponse>();

        Assert.Equal("fr", batch!.LanguageCode);
        Assert.Equal("Bienvenue", batch.Subjects["1"]["DisplayName"]);
    }

    // ------------------------------------------------------------------ map-time checks

    [Fact]
    public async Task Container_WithoutRequestServices_ThrowsAtMapTime()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        using var second = SecondCopy(new InMemoryTranslationStore(), new InMemoryLanguageStore());

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            app.MapTranslationEndpoints("/api/admin/translations", o => o.Container = second));

        Assert.Contains("RequestServices", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASecondCopyWithNothingExposed_MapsNothing()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddMultiLingual()
            .UseCustomStores(_ => new InMemoryTranslationStore(), _ => new InMemoryLanguageStore())
            .ExposeOverHttp(e => e.Allow("MediaFile"))
            .Build();

        var services = new ServiceCollection();
        services.AddMultiLingual().UseCustomStores(_ => new InMemoryTranslationStore(), _ => new InMemoryLanguageStore()).Build();
        await using var second = services.BuildServiceProvider();

        await using var app = builder.Build();
        app.MapTranslationEndpoints("/api/admin/translations", o =>
        {
            o.Container       = second;
            o.RequestServices = _ => second;
        });
        await app.StartAsync();

        // The main container exposes MediaFile, but the second container's (empty) list decides.
        var response = await app.GetTestClient().GetAsync("/api/admin/translations/MediaFile/1");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// <c>RequestServices</c> without <c>Container</c>: the routes are mapped from the main
    /// container's exposed list, but a request reads the other copy's, which that copy never
    /// registered. Every name is then a 404, as an unexposed name is — not a 500.
    /// </summary>
    [Fact]
    public async Task RequestServices_ToACopyThatExposesNothing_Answers404_Not500()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddMultiLingual()
            .UseCustomStores(_ => new InMemoryTranslationStore(), _ => new InMemoryLanguageStore())
            .ExposeOverHttp(e => e.Allow("MediaFile"))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMultiLingual().UseCustomStores(_ => new InMemoryTranslationStore(), _ => new InMemoryLanguageStore()).Build();
        await using var second = services.BuildServiceProvider();

        await using var app = builder.Build();
        app.MapTranslationEndpoints("/api/admin/translations", o => o.RequestServices = _ => second);
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/api/admin/translations/MediaFile/1");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>The preview.3 signatures still exist, so code compiled against them runs unchanged.</summary>
    [Fact]
    public void ThePreview3MappingSignatures_AreStillThere()
    {
        var extensions = typeof(Microsoft.Extensions.DependencyInjection.LanguageEndpointRouteBuilderExtensions);
        Assert.NotNull(extensions.GetMethod("MapLanguageEndpoints", [typeof(IEndpointRouteBuilder), typeof(string)]));

        var translations = typeof(Microsoft.Extensions.DependencyInjection.TranslationEndpointRouteBuilderExtensions);
        Assert.NotNull(translations.GetMethod("MapTranslationEndpoints", [typeof(IEndpointRouteBuilder), typeof(string)]));
    }

    // ------------------------------------------------------------------ helpers

    private static readonly string[] OneId = ["1"];

    private static object Body(string language, string property, string value) => new
    {
        translations = new Dictionary<string, Dictionary<string, string?>> { [language] = new() { [property] = value } }
    };

    private static ServiceProvider SecondCopy(InMemoryTranslationStore translations, InMemoryLanguageStore languages)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMultiLingual()
            .UseCustomStores(_ => translations, _ => languages)
            .ExposeOverHttp(e => e.Allow("BrandingText"))
            .Build();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>A request's scope in the second container, disposed with the request.</summary>
    private sealed class SecondScope(ServiceProvider root) : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope = root.CreateAsyncScope();

        public IServiceProvider Services => _scope.ServiceProvider;

        public ValueTask DisposeAsync() => _scope.DisposeAsync();
    }

    /// <summary>
    /// The main copy (languages en, ar; exposes MediaFile) with <c>UseMultiLingual()</c> and the
    /// default routes, and a second copy (languages fr, en; exposes BrandingText) whose routes are
    /// mapped under <c>/api/admin</c>.
    /// </summary>
    private sealed class TwoCopyApp : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ServiceProvider _second;

        public HttpClient Client { get; private set; } = null!;

        public InMemoryTranslationStore MainTranslations { get; } = new();

        public InMemoryLanguageStore MainLanguages { get; } = new();

        public InMemoryTranslationStore SecondTranslations { get; } = new();

        public InMemoryLanguageStore SecondLanguages { get; } = new();

        private TwoCopyApp()
        {
            _second = SecondCopy(SecondTranslations, SecondLanguages);

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMultiLingual()
                .UseCustomStores(_ => MainTranslations, _ => MainLanguages)
                .ExposeOverHttp(e => e.Allow("MediaFile"))
                .Build();
            builder.Services.AddScoped(_ => new SecondScope(_second));

            _app = builder.Build();
            _app.UseMultiLingual();

            Func<HttpContext, IServiceProvider> second = http => http.RequestServices.GetRequiredService<SecondScope>().Services;

            _app.MapLanguageEndpoints();
            _app.MapTranslationEndpoints();
            _app.MapLanguageEndpoints("/api/admin/languages", o =>
            {
                o.RequestServices = second;
                o.MapPurge        = false;
            });
            _app.MapTranslationEndpoints("/api/admin/translations", o =>
            {
                o.Container       = _second;
                o.RequestServices = second;
            });
        }

        public static async Task<TwoCopyApp> StartAsync()
        {
            var app = new TwoCopyApp();
            await app._app.StartAsync();
            app.Client = app._app.GetTestClient();

            await CreateAsync(app._app.Services, "en", "ar");
            await CreateAsync(app._second, "fr", "en");
            return app;
        }

        private static async Task CreateAsync(IServiceProvider root, params string[] codes)
        {
            await using var scope = root.CreateAsyncScope();
            var manager = scope.ServiceProvider.GetRequiredService<ILanguageManager>();
            foreach (var code in codes)
                await manager.CreateAsync(new NewLanguage { Code = code, Name = code.ToUpperInvariant() });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            await _second.DisposeAsync();
        }
    }
}
