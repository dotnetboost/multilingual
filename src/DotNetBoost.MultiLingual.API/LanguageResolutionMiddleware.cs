using DotNetBoost.MultiLingual.Core;
using DotNetBoost.MultiLingual.Core.Interfaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using System.Globalization;

namespace DotNetBoost.MultiLingual.API;

/// <summary>
/// Resolves the language of every request from the <c>Accept-Language</c> header:
/// <list type="number">
///   <item>The best quality-weighted match among ACTIVE languages — exact (<c>en-US</c>) first,
///   then the bare language part (<c>en</c>).</item>
///   <item>The system default language.</item>
/// </list>
/// The result is applied to the scoped <see cref="ILanguageContext"/> and reported on the
/// <c>Content-Language</c> response header, so callers can tell what they got. <c>Vary:
/// Accept-Language</c> is added too, so caches keep one copy per language. It is also set as
/// <see cref="CultureInfo.CurrentUICulture"/> for the rest of the pipeline — see
/// <see cref="MultiLingualRequestOptions"/>.
/// </summary>
/// <param name="next">The rest of the pipeline.</param>
/// <param name="catalog">The language list.</param>
/// <param name="options">What else the resolved language is applied to.</param>
internal sealed class LanguageResolutionMiddleware(RequestDelegate next, ILanguageCatalog catalog, MultiLingualRequestOptions options)
{
    /// <summary>Resolves the language, then runs the rest of the pipeline.</summary>
    public async Task InvokeAsync(HttpContext context, ILanguageContext languageContext)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(languageContext);

        // Bootstrapping: with no languages configured yet, leave the request unresolved so the
        // language endpoints still work. Anything that needs a language throws a clear 409.
        if (!await ApplyAsync(context.Request, catalog, languageContext, context.RequestAborted))
        {
            await next(context);
            return;
        }

        context.Response.Headers[HeaderNames.ContentLanguage] = languageContext.Current.Code;
        context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptLanguage);

        // Set here, in the method that awaits the rest of the pipeline, so everything downstream
        // sees it. It does not reach an exception handler registered further out: that runs after
        // this method has returned, and with it the culture it set.
        if (options.SetCurrentUICulture)
            languageContext.ApplyUiCulture(options.SetCurrentCulture);

        await next(context);
    }

    /// <summary>
    /// Applies the request's language to <paramref name="languageContext"/> — the negotiated one,
    /// else the default — by <see cref="AcceptLanguageNegotiation"/>'s rule. False, and nothing
    /// applied, while no language exists yet.
    /// </summary>
    internal static async Task<bool> ApplyAsync(
        HttpRequest request, ILanguageCatalog catalog, ILanguageContext languageContext, CancellationToken ct)
    {
        var all             = await catalog.GetAllAsync(ct);
        var defaultLanguage = all.FirstOrDefault(l => l.IsDefault);
        if (defaultLanguage is null)
            return false;

        var (resolved, honoured) = AcceptLanguageNegotiation.Read(request, all);
        languageContext.Apply(resolved ?? defaultLanguage, defaultLanguage, honoured);
        return true;
    }
}

/// <summary>Pipeline registration.</summary>
public static class MultiLingualApplicationBuilderExtensions
{
    /// <summary>
    /// Adds <c>Accept-Language</c> resolution to the pipeline. Place it before the endpoints
    /// that serve translatable content — after <c>UseRouting</c> keeps the intent obvious.
    /// </summary>
    public static IApplicationBuilder UseMultiLingual(this IApplicationBuilder app) =>
        app.UseMultiLingual(static _ => { });

    /// <summary>
    /// Adds <c>Accept-Language</c> resolution to the pipeline, applying <paramref name="configure"/>
    /// to what the resolved language is carried over to:
    /// <code>
    /// app.UseMultiLingual(o =&gt; o.SetCurrentCulture = true);
    /// </code>
    /// </summary>
    public static IApplicationBuilder UseMultiLingual(this IApplicationBuilder app, Action<MultiLingualRequestOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new MultiLingualRequestOptions();
        configure(options);
        return app.UseMiddleware<LanguageResolutionMiddleware>(options);
    }
}

/// <summary>What <c>UseMultiLingual()</c> carries the resolved language over to, besides <see cref="IMultiLingualManager.CurrentLanguage"/>.</summary>
public sealed class MultiLingualRequestOptions
{
    /// <summary>
    /// Set <see cref="CultureInfo.CurrentUICulture"/> to the resolved language, so localizers that
    /// read it — <c>.resx</c> ones, and framework validation messages — answer in the same language
    /// as translated content. Default: <c>true</c>.
    /// </summary>
    public bool SetCurrentUICulture { get; set; } = true;

    /// <summary>
    /// Also set <see cref="CultureInfo.CurrentCulture"/>, which changes how numbers and dates are
    /// parsed and formatted — <c>12,5</c> rather than <c>12.5</c> for a German caller, in form and
    /// route values as well as in output. Default: <c>false</c>. Only applies when
    /// <see cref="SetCurrentUICulture"/> is on.
    /// </summary>
    public bool SetCurrentCulture { get; set; }
}
