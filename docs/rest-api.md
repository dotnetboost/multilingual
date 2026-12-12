# REST API

```bash
dotnet add package DotNetBoost.MultiLingual.API --prerelease
```

```csharp
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<MultiLingualExceptionHandler>();
builder.Services.AddOpenApi(o => o.AddAcceptLanguageParameter());   // optional, net10.0

var app = builder.Build();

app.UseExceptionHandler();
app.UseMultiLingual();                          // Accept-Language → the request's language
app.MapLanguageEndpoints().RequireAuthorization("admin");
app.MapTranslationEndpoints().RequireAuthorization("content-editor");
```

Four separate pieces, each usable on its own: the middleware, the language endpoints, the
translation endpoints, and the problem details mapping.

## `Accept-Language`

`app.UseMultiLingual()` resolves every request's language from the header — the best
quality-weighted match among **active** languages, exact (`en-US`) first, then the bare language
part (`en`), then the system default. `*` never selects a language, since "anything" is what the
default already is, but it does make falling back to the default count as honoured.

The result is what `IMultiLingualManager.CurrentLanguage`, the EF Core interceptors and the
localizer all read. Two response headers say what happened:

```
Content-Language: ar
Vary: Accept-Language
```

`Vary` is there so caches keep one copy per language. `WasRequestedLanguageHonoured` is false when
the caller named a language that does not exist or is inactive.

Place the middleware before the endpoints. With no languages configured yet it leaves the request
unresolved, so the language endpoints still work while you create the first one.

It also sets `CultureInfo.CurrentUICulture` for the rest of the pipeline, which is what framework
components that cannot hold a scope read:

```csharp
app.UseMultiLingual(o =>
{
    o.SetCurrentUICulture = false;   // default: true
    o.SetCurrentCulture   = true;    // default: false — it changes how numbers and dates parse
});
```

See [localized messages](localization.md#which-language) for when that matters.

### Negotiating without the middleware

The rule is public, in `AcceptLanguageNegotiation`, for code that picks a language without
`UseMultiLingual()`: a route outside the pipeline branch it runs in, or text read against
[a second copy of the library](#a-second-copy-of-the-library) whose languages differ from the main
one's.

```csharp
// The best active match, or null. Nothing is applied anywhere.
LanguageInfo? match = AcceptLanguageNegotiation.Negotiate(http.Request, languages);

// The best match among a copy's languages, else its default — from that copy's language cache.
LanguageInfo reading = await AcceptLanguageNegotiation.ResolveAsync(http.Request, secondManager.Languages, ct);
```

Neither sets the request's language; pass the result to `UseLanguageAsync(code)` for that.

## The language endpoints

`app.MapLanguageEndpoints()` maps language administration under `/api/languages` (pass another
prefix if you like) and returns the route group:

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/languages` | Every language, default first |
| `GET` | `/api/languages/{code}` | One language (`404` if unknown) |
| `POST` | `/api/languages` | Create. The first one becomes the default |
| `PUT` | `/api/languages/{code}` | Replace name, direction and active flag |
| `DELETE` | `/api/languages/{code}` | Delete (refused for the default, or while it still has content) |
| `POST` | `/api/languages/{code}/set-default` | Promote to default, demoting the previous one atomically |
| `DELETE` | `/api/languages/{code}/translations` | Purge every translation in that language |

```bash
curl -X POST http://localhost:5160/api/languages \
  -H "Content-Type: application/json" \
  -d '{"code":"ar","name":"العربية","direction":"rtl"}'
```

`direction` is `ltr` or `rtl`; omit it and it is derived from the code. The rules these endpoints
enforce are on the [Languages](languages.md) page.

### Securing the endpoints

**The generated endpoints are anonymous**, as every `Map…` in ASP.NET Core is. A library cannot
know which authorization policies an application has declared: requiring one here would either
invent a policy name every consumer has to define, or fail at startup for any application that has
not configured authentication. Protecting them is the application's decision — and the route group
is returned so that it takes one line:

```csharp
app.MapLanguageEndpoints().RequireAuthorization("admin");
```

> **Do this before you deploy.** These endpoints change what *every* client of the application
> sees — deactivating a language, or moving the default, changes the content everyone is served —
> and `DELETE /api/languages/{code}/translations` deletes content outright, with no undo.

The [`samples/`](../samples) apps map them without `[Authorize]` on purpose: they are showcases and
run without an identity provider. Do not copy that part into a real application.

### Leaving the purge route out

`DELETE {prefix}/{code}/translations` removes every translation in a language at once. Where rows
should only be cleared one subject at a time, do not map it:

```csharp
app.MapLanguageEndpoints(configure: o => o.MapPurge = false);
```

## The translation endpoints

`app.MapTranslationEndpoints()` maps reads and writes of translation rows under `/api/translations`
(pass another prefix if you like) and returns the route group. They are the CRUD every consumer
would otherwise hand-write, built on `IMultiLingualManager.For(entityName, entityId)`:

| Method | Route | Description |
|---|---|---|
| `GET` | `/api/translations/{entityName}/{entityId}` | Every stored language |
| `GET` | `/api/translations/{entityName}/{entityId}/resolved` | The request's language, with the default-language fallback applied |
| `PUT` | `/api/translations/{entityName}/{entityId}` | Upsert every supplied language, as one batch |
| `POST` | `/api/translations/{entityName}/resolve` | Many ids at once, in the request's language — one query |
| `DELETE` | `/api/translations/{entityName}/{entityId}` | Every language of that subject |

### Nothing is exposed until you say so

An open `{entityName}` route would be a write-anything-anywhere surface: any caller could write
translation rows for any entity in the system, including ones you never meant to expose. So the
names are listed at registration, and **nothing is served until they are**:

```csharp
builder.Services
    .AddMultiLingual()
    .UseEntityFrameworkCore<AppDbContext>()
    .ExposeOverHttp(e => e
        .Allow("MediaFile")        // by name, for a type your application does not own
        .Allow<Product>()          // by type; the name is resolved through [MultiLingualEntity]
        .Allow<Category>())
    .Build();
```

An unlisted name answers `404` on every verb — not `403`, which would confirm which entity names
exist. With nothing allowed at all, `MapTranslationEndpoints()` maps nothing and logs a warning at
startup, rather than serving a surface on which every request 404s. Calling `ExposeOverHttp` more
than once adds to the same list.

### Writing

`PUT` takes every language in one body and writes them in a single store operation, so a three-
language edit is one upsert rather than three:

```bash
curl -X PUT http://localhost:5160/api/translations/MediaFile/8b1f…/ \
  -H "Content-Type: application/json" \
  -d '{"translations":{
        "en":{"AltText":"A red chair","Caption":"Our bestseller"},
        "ar":{"AltText":"كرسي أحمر"}
      }}'
```

A `null` value removes that stored row; a language or property the body omits is left alone. An
unknown language code is a `404` problem (`LanguageNotFound`), reported at the request, not after
half the batch has been written.

Refused before anything is written, as `400` problems: a blank id, an id longer than 64 characters
(`EntityKey.MaxLength`), and a property name longer than 128 characters — the column's length; that
one is a validation problem naming each offending field.

What the route does **not** check, because a subject has no columns of its own: property names are
free (any name is stored as a row), the default language is a row like any other, and values have
no length limit. An empty or whitespace value is stored as written; only `null` removes a row. An
application that needs those rules — a fixed set of property names, a cap on the value, no row for
the default language — writes its own route over `For(entityName, entityId)`.

### Reading a page at once

`POST .../resolve` is the one to use for a listing: it resolves every id in one query, with the
same current-language-then-default-language fallback the EF Core interceptors apply.

```bash
curl -X POST http://localhost:5160/api/translations/MediaFile/resolve \
  -H "Content-Type: application/json" -H "Accept-Language: ar" \
  -d '{"entityIds":["8b1f…","9c2a…"]}'
```

Ids with nothing stored are simply absent from the response.

### Securing them

As with the language endpoints, they are **anonymous** until you say otherwise — and these *write
content*:

```csharp
app.MapTranslationEndpoints().RequireAuthorization("content-editor");
```

> The exposure list decides which entities are reachable. It is not an authorization check: it
> cannot tell one caller from another. Compose a policy on the group as well.

## A second copy of the library

An application can run more than one copy of the library: one bound to its main `DbContext` in the
main container, and another — its own languages and the text it translates for itself, say — in a
second `IServiceCollection` it builds. Both sets of routes can be mapped. The options say where a
request's services come from:

```csharp
// The second copy's scope for this request, disposed with it.
Func<HttpContext, IServiceProvider> second =
    http => http.RequestServices.GetRequiredService<SecondScope>().Services;

app.MapLanguageEndpoints("/api/admin/languages", o =>
    {
        o.RequestServices = second;
        o.MapPurge        = false;
    })
    .RequireAuthorization("admin");

app.MapTranslationEndpoints("/api/admin/translations", o =>
    {
        o.Container       = secondRoot;   // its ExposeOverHttp list decides what is mapped
        o.RequestServices = second;       // its manager reads and writes its store
    })
    .RequireAuthorization("admin");
```

| Option | Default | What it does |
|---|---|---|
| `LanguageEndpointOptions.RequestServices` | `HttpContext.RequestServices` | Where a request's `IMultiLingualManager` comes from |
| `LanguageEndpointOptions.MapPurge` | `true` | Maps `DELETE {prefix}/{code}/translations` |
| `TranslationEndpointOptions.Container` | `endpoints.ServiceProvider` | The container whose exposed list is read, once, at map time |
| `TranslationEndpointOptions.RequestServices` | `HttpContext.RequestServices` | Where a request's manager and exposed list come from. Required when `Container` is set: mapping throws otherwise, so one container's list is never paired with another's manager |

`UseMultiLingual()` resolves the **main** container's language. When `RequestServices` is set, the
translation routes negotiate `Accept-Language` against the second copy's own active languages, by
the same rule, and report what they picked on `Content-Language`, so `.../resolved` and
`.../resolve` answer in a language that copy has. Problem details are still localized through the
request's own services.

## Base-language mode and subjects

Subjects addressed this way have no columns of their own, so in
[base-language mode](base-language.md) every language they carry — the base language included — is
a translation row. Do not address one of your own `[MultiLingual]` entities this way in that mode:
its base-language values belong in its own columns, and a row written here for that language would
be invisible to every query. Expose such entities by type (`Allow<Product>()`) and write their base
language through the entity itself.

## Problem details

`MultiLingualExceptionHandler` turns the library's exceptions into `ProblemDetails`, so a
controller needs no checks of its own — `For(product).Clear(languageCode)` with a bad code is a 404
response without an `if` in sight.

```csharp
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<MultiLingualExceptionHandler>();
// …your own handlers after it
app.UseExceptionHandler();
```

| Exception | Status |
|---|---|
| `LanguageNotFoundException` | 404 |
| `UnknownLanguageException` | 400 |
| `InvalidLanguageException` | 400 |
| `LanguageConflictException` | 409 |
| `NoLanguageConfiguredException` | 409 |
| `BaseLanguageRequiredException` | 409 |
| `BaseLanguageNotTranslatableException` | 409 |

Titles and details are looked up in the JSON message files when
[the localizer](localization.md#the-librarys-own-problem-details) is configured, so the error text
arrives in the caller's language too.

## OpenAPI

The language is resolved by middleware rather than bound to a handler parameter, so nothing
advertises it — which would leave Scalar or Swagger with no way to exercise it. One line puts it
back in the document, with the live list of active codes as the enum, so the UI offers a dropdown
of exactly the languages this instance serves:

```csharp
builder.Services.AddOpenApi(o => o.AddAcceptLanguageParameter());
```

Mark an operation (or a whole controller) `[LanguageAgnostic]` to leave it off. The transformer
needs the built-in OpenAPI support from ASP.NET Core 9, so it ships for `net10.0` only; everything
else in the package targets `net8.0` as well.
