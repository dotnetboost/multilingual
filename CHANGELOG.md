# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0-preview.4] - 2026-12-17

Serves a second copy of the library — one built in an application's own `IServiceCollection` —
over HTTP, and makes the `Accept-Language` rule public for code that negotiates without the
middleware. Every call that compiled against preview.3 compiles, runs without recompiling, and
behaves the same, apart from the two 500s below, which are now 400s, and a concurrency conflict on
PostgreSQL or SQL Server, which now surfaces as `DbUpdateConcurrencyException` (a
`DbUpdateException`, so existing `catch` blocks still catch it).

### Added
- **`MapLanguageEndpoints(configure)`** and **`MapLanguageEndpoints(prefix, configure)`**, new
  overloads beside the unchanged `MapLanguageEndpoints(prefix)`, with `LanguageEndpointOptions`: `RequestServices`
  says where a request's `IMultiLingualManager` comes from (default: `HttpContext.RequestServices`),
  and `MapPurge = false` leaves out `DELETE {prefix}/{code}/translations`.
- **`MapTranslationEndpoints(configure)`** and **`MapTranslationEndpoints(prefix, configure)`**,
  new overloads beside the unchanged `MapTranslationEndpoints(prefix)`, with `TranslationEndpointOptions`: `Container`
  is the container whose `ExposeOverHttp` list decides what is mapped (default:
  `endpoints.ServiceProvider`), and `RequestServices` where a request's manager and exposed list
  come from. `Container` without `RequestServices` throws at map time. With `RequestServices` set,
  the routes negotiate `Accept-Language` against that copy's own languages, since
  `UseMultiLingual()` resolves only the main container's, and report the result on
  `Content-Language`.
- **`AcceptLanguageNegotiation.Negotiate(request, languages)`** and
  **`ResolveAsync(request, languageAccessor)`**, in the API package: the rule `UseMultiLingual()`
  applies — highest quality first, exact code then without the region, active languages only, `*`
  and `q=0` selecting nothing — for code that negotiates without the middleware. The middleware now
  goes through the same code. `ResolveAsync` uses the accessor's cached lookups, not a store read.

### Fixed
- **`PUT {prefix}/{entityName}/{entityId}` answers 400, not 500, for an id over 64 characters or a
  property name over 128.** The id was refused by an `InvalidOperationException` the problem filter
  did not catch, and the property name by the database. Both are now checked before the write, as
  problem details; the property name as a validation problem naming each field.
- **A concurrency conflict now surfaces as `DbUpdateConcurrencyException` on PostgreSQL and SQL
  Server.** In a save that writes translations without a retrying strategy, the save interceptor
  rolled back its own transaction from EF's `ThrowingConcurrencyException` hook. EF raises that hook
  while it is still reading the batch's results, so the engine refused the `ROLLBACK` ("a command
  is already in progress" on PostgreSQL, "an open DataReader" on SQL Server), and the caller got a
  `DbUpdateException` wrapping that error instead of the concurrency exception. No transaction was
  left open and nothing was stored, but code that handles `DbUpdateConcurrencyException` never saw
  one. The rollback now waits for EF's `DbContext.SaveChangesFailed` event, raised once the reader
  is closed. SQLite accepts the rollback either way, which is why the provider tests passed; a new
  integration test covers both engines, both save methods, with and without a retrying strategy.
  Under a retrying strategy the save was already unaffected.

### Security
- **Aspire moved from 13.6.4 to 13.6.5**, for
  [GHSA-f7vh-h5g3-7jrh](https://github.com/advisories/GHSA-f7vh-h5g3-7jrh) (CVE-2026-120006), an
  elevation-of-privilege vulnerability in `Aspire.Hosting` and `Aspire.Hosting.AppHost` below
  13.6.5. Only the local AppHost uses Aspire; no shipped package depends on it, so nothing
  that consumes the library is affected. NuGet's audit fails the restore on 13.6.4, which is what
  this unblocks.
- Aspire 13.6.5 needs `Microsoft.Extensions.*` 10.0.14, so on net10.0 the tests, samples and the AppHost now take it. The shipped
  packages keep their 10.0.12 floor: nothing that consumes them has to move.

## [1.0.0-preview.3] - 2026-11-04

Makes the library safe to share a `DbContext` with other libraries' `SaveChanges` interceptors,
which composing it with DotNetBoost.Auditing in one context showed it was not, and lets an editor
read and write every language at once in base-language mode without switching the request's
language.

### Added
- **`ITranslationAccessor<T>.SetAll(byLanguage)`** and **`GetAllAsync(includeBase: true)`**: an
  editor's write and read of every language at once, the base language included, under any
  `Accept-Language` and without switching the current language. In base-language mode `SetAll`
  writes the base language to the entity's columns even while another language is current, and
  never as that language's translation; an entity may be created this way in any language.
  `GetAllAsync(includeBase: true)` reads the base columns as stored, from the database under EF
  Core. Outside base-language mode, `SetAll` is `Set` per language and `includeBase` adds nothing.
  See [editing every language at once](docs/base-language.md#editing-every-language-at-once).
  Both are new members of `ITranslationAccessor<T>`, which only a class implementing it itself
  would notice.
- **`.OwnTransactions(bool)`** (EF Core). The save interceptor opens a transaction of its own only
  when a save writes translations and the caller has none, so another interceptor cannot count on
  one for every save. `false` leaves the transaction to the application: a save that writes
  translations without one is refused before anything is written, instead of half of it landing
  outside a transaction. Default `true`, as before.
- **[Sharing a DbContext with other SaveChanges interceptors](docs/limitations.md#sharing-a-dbcontext-with-other-savechanges-interceptors).**
  What each hook does, and what to do per setup: nothing without a retrying strategy, or open the
  transaction yourself around `SaveChanges` to cover saves that write no translations; under a
  retrying strategy, register `UseMultiLingual` before the other interceptors. It also says why
  EF's usual `acceptAllChangesOnSuccess: false` retry pattern breaks beside an interceptor that
  saves again.
- **[Storing text about another library's entity](docs/reading-and-writing.md#storing-text-about-another-librarys-entity).**
  A checklist for subjects: nothing deletes their rows unless the application does, and
  `PurgeOrphanedTranslationsAsync` does not cover them.

### Fixed
- **A save issued by another interceptor from inside ours wiped ours.** An interceptor registered
  before `UseMultiLingual` runs its `SavedChanges` first; a `SaveChanges` it issued there
  (Auditing's deferred pass does) restarted this interceptor's save. The outer save's translation
  deletes were lost, leaving the rows behind, and its transaction was committed from inside the
  nested save, so a failure afterwards rolled nothing back. Saves are now counted per context: a
  nested one adds its work to the outer save, and only the outermost completion writes, commits or
  rolls back. A save that EF never reported as finished (an interceptor's `SavingChanges` threw) is
  not mistaken for one still in flight.
- **An interceptor registered after `UseMultiLingual` did its post-save work outside the
  transaction.** The save interceptor committed its own transaction in its `SavedChanges`, and EF
  runs interceptors in the order they were added, so an audit trail registered after it wrote its
  entries once the entity was already committed, and a failure there rolled nothing back. When
  another `SaveChanges` interceptor follows it, the commit now waits for EF's
  `DbContext.SavedChanges` event, raised once every interceptor has finished, and a failure in any
  of them rolls everything back. That commit is synchronous, as the event is.
- **A concurrency conflict or a cancelled save left this interceptor's transaction open.** EF
  reports neither through `SaveChangesFailed`, only through `ThrowingConcurrencyException` and
  `SaveChangesCanceled`, which were not handled. Both now roll back the transaction and restore the
  change tracker, as a failed save always did.
- **A rolled-back save left rows another interceptor added during it tracked**, under keys the
  rollback had un-issued, so retrying the save on the same context failed on a duplicate key. The
  change tracker is now put back as it was before the save, those rows detached, as translation
  rows always were.

### Known limitations
- **Under a retrying execution strategy**, an interceptor registered *before* `UseMultiLingual`
  that waits for the outermost save still finishes after the commit, which has to happen inside the
  strategy. Register `UseMultiLingual` first there; see
  [sharing a DbContext](docs/limitations.md#sharing-a-dbcontext-with-other-savechanges-interceptors).

## [1.0.0-preview.2] - 2026-10-10

Closes the gaps a side-by-side consumer found: an application composing this library with
`DotNetBoost.Media` had to reimplement the fallback rule and the whole translation CRUD in its own
code. Both now ship here.

### Added
- **`IMultiLingualManager.For(entityName, entityId)`** and **`ForMany(entityName, entityIds)`** —
  translations for a *subject* addressed by name and id rather than by instance, for per-language
  text about something whose CLR type the application does not own (another library's `MediaFile`,
  a row read with raw SQL). `ITranslationSubject` reads with the same
  current-language-then-default-language fallback the EF Core interceptors apply, **from the same
  code**, so the two can no longer answer the same rows differently. `ForMany(...).GetAsync()` is
  one store read for the whole page, not one per id. No property names are validated — there is no
  type to validate them against — and the id may be an `int`, `long`, `Guid` or `string`, formatted
  by the library, so `For("X", 42)` and `For("X", "42")` reach the same rows.
- **`app.MapTranslationEndpoints()`** (API) — the translation CRUD every consumer was hand-writing:
  `GET`, `GET …/resolved`, `PUT` (every language in one batch, one store write), `POST …/resolve`
  (many ids, one query) and `DELETE`. Built on the subject API above, so it is thin.
- **`.ExposeOverHttp(e => e.Allow("MediaFile").Allow<Product>())`** — the opt-in those endpoints
  require. An open `{entityName}` route would let any caller write translation rows for any entity
  in the system, so nothing is served until it is listed; an unlisted name answers `404`, not `403`,
  which would confirm which names exist. With nothing exposed, `MapTranslationEndpoints()` maps
  nothing and logs a warning at startup. Authorization stays the application's: compose it on the
  returned route group, as with `MapLanguageEndpoints()`.
- **A *Key discovery* rule in the published spec.** The `[Key]` → `Id` → `{TypeName}Id` order was
  always implemented and never written down, so nothing versioned it and nothing tested it — which
  is how DotNetBoost.Media came to resolve a composite key where this library refuses one, with
  both still publishing v1. The README's Entity Addressing table now carries it, and
  `AddressingVersion`'s "bump it for ANY change" list names all five rule areas: entity-name
  resolution, key discovery, key formatting, unset-key detection, and the two length limits.
- `EntityAddressing` gained `AssertUnsetDetection(isKeyUnset, libraryName)` and
  `AssertKeyDiscovery(discoverKey, libraryName)`, and `AssertAgreesWith` takes both as optional
  arguments. The constants alone cannot speak for behaviour, and behaviour is where two libraries
  actually drift. Both throw `InvalidOperationException` naming the difference, like the rest of
  the suite, so they stay usable from any test framework or a startup check.
- **`EntityKey.AddressingVersion`** — the version of *DotNetBoost Entity Addressing*, now written
  out as a spec in the README: how an entity name is resolved, how a key is discovered and
  formatted, when a key counts as unset, and the two length limits. Every DotNetBoost library sharing subject addressing publishes the same constant,
  so a consumer joining rows across two of them asserts one equality instead of writing its own
  theory table, and a deliberate format change fails loudly everywhere rather than quietly
  stranding stored rows.
- The conformance suite for that spec now runs against this library as part of its own test suite,
  so the version it publishes is one it is held to rather than one it merely claims. Comparing the
  two constants is all a consumer needs; there is nothing further to install.

### Changed
- `UseEntityFrameworkCore<TContext>()` and `PurgeOrphanedTranslations[Async]<TContext>()` no longer
  constrain `TContext` to `IMultiLingualDbContext`: any `DbContext` that calls
  `ApplyMultiLingual()` in `OnModelCreating` works. The provider always read the two tables through
  `context.Set<T>()`, never through the interface's properties, so the constraint only made contexts
  declare members nothing called. No behaviour change.

### Deprecated
- **`IMultiLingualDbContext`** is obsolete and read by nothing. Stop implementing it; the
  `DbSet<Translation>` and `DbSet<Language>` properties it required can go too, unless your own code
  queries those rows — they map to the same tables either way. It is kept for one release so an
  existing context still compiles.

### Fixed
- **A whitespace-only string key was accepted and filed rows under it.** It is not "unset" — `"   "`
  has a length — so it passed `ToKeyString` unchanged, while DotNetBoost.Media refused the same
  value as its spec row has always said ("a key must not be empty or whitespace"). Translations
  written under such a key could never be joined to another library's rows. `ToKeyString` now
  refuses empty and whitespace, at the call that made the mistake. Found by running Media's
  conformance suite against this library for the first time — neither repo's own tests could see
  it, which is the whole argument for the suite.
- The README's Entity Addressing table claimed entity names are "compared case-insensitively, as a
  case-insensitive database collation would". They are compared as written, with a plain `==` that
  the database's own collation decides — case-sensitive under PostgreSQL's default, insensitive
  under SQL Server's. The row now says so, and says to pass the resolved name rather than one typed
  by hand. DotNetBoost.Media behaves identically here, so nothing diverged; the claim was simply
  stronger than the code.

## [1.0.0-preview.1] - 2026-09-25

First public release: translatable content for any entity, driven by a `[MultiLingual]` attribute,
with Entity Framework Core, MongoDB and Dapper providers and ASP.NET Core integration. The API may
still change before 1.0.0.

| Package | Contents |
|---|---|
| `DotNetBoost.MultiLingual.Core` | Attributes, the engine and its contracts. No EF Core or ASP.NET Core dependency. |
| `DotNetBoost.MultiLingual.EntityFrameworkCore` | The EF Core provider: mapping, interceptors, translated queries. |
| `DotNetBoost.MultiLingual.MongoDb` | The MongoDB provider: two collections, class-map unmapping, session-scoped writes. |
| `DotNetBoost.MultiLingual.Dapper` | The Dapper provider: the EF Core provider's own schema, optional schema creation, transaction-scoped writes. |
| `DotNetBoost.MultiLingual.API` | `Accept-Language` middleware, language endpoints, problem details, OpenAPI. |
| `DotNetBoost.MultiLingual.Localization` | `IStringLocalizer` over JSON files, in the same language as the content. |

All six target `net8.0` and `net10.0`, and are tested on SQL Server, PostgreSQL, SQLite and
MongoDB 8.0. On `net8.0` they need only the 8.0 line of `Microsoft.Extensions` (and EF Core 8), so an
application keeps the versions its runtime ships.

### One service for application code
- `IMultiLingualManager` is the only service an application injects besides the `DbContext`, in the spirit of
  DotNetBoost.Settings' `ISettingManager`: `CurrentLanguage` / `UseLanguageAsync`, `Languages` (find
  and administer), `For(entity)` (read every language, `Set`, `Clear`, and — without EF Core —
  `SaveAsync` / `DeleteAsync`), and `LocalizeAsync` for providers without a change tracker.
- `For(entity).Set` / `Clear` check the language at once: an unknown one throws
  `LanguageNotFoundException` (404), the base language `BaseLanguageNotTranslatableException` (409).
- The engine services behind it are internal. Storage providers build on the public store contracts
  and `ITranslationWriter`.

### Declaring translatable content
- `[MultiLingual]` on a class (every string property) or on individual properties, with
  `[NotMultiLingual]` to opt one out.
- `[MultiLingualEntity("name")]` or `[MultiLingual(EntityName = "name")]` fixes the name translations
  are stored under, so a class can be renamed without losing them.
- Mistakes fail at startup or on first use, not in stored data: invalid declarations, two entities
  sharing a name (internal types included), mappings that disagree with the configured mode, and
  keys longer than the 64 characters a translation key holds.

### Two storage modes
- **Default:** every language, including the default, lives in one `Translations` table; translatable
  properties have no column.
- **Base language** (`AddMultiLingual(o => o.BaseLanguage = "en")`): one language stays in each
  entity's own columns — readable in any SQL client, adoptable on a database that already has them —
  and every other language lives in `Translations`, falling back to the column.

### Reading
- Every query is translated, with EF Core's own methods: entities come back with their
  translatable properties — and those of their included navigations — in the request's language,
  falling back to the default language (and in base-language mode to the column), loaded by the
  query's own SQL statement. `ToListAsync`, `First…` / `Single…`, `Find`, streaming, sync queries,
  explicit loading, split queries and every kind of `Include` are covered.
- A tracked entity a later query finds again is refreshed only where nobody has edited it since.
- Also covered: lazy-loading proxies, compiled queries, `Concat` / `Union`, queries composed on
  `FromSql`, `ExecuteUpdate`, automatic includes, and inheritance — a query over a base type fills
  the properties each derived type adds.
- `Translation` and `Language` are no longer sealed, so a model that uses EF Core's lazy-loading
  proxies can include them; a proxy is named and described as the entity class it stands for.

### Querying on translated text
- Plain LINQ: every read of a translatable property in `Where`, `OrderBy` and `Select` — through
  navigations and nested collections, and in `Count`, `Any` or `ExecuteDelete` — is the value a read
  would show, in the database. Ordinary column filters are untouched and keep their indexes.
- `InLanguage("fr")` reads one query in another language; `IgnoreTranslations()` reads the stored
  columns, and in the default mode refuses a query that reads a translatable property, instead of
  silently returning `null`.
- One compiled query serves every language: the SQL holds placeholders, filled in per execution
  by a command interceptor. Entity and property names are literals, so there are no per-value
  parameters.

### Writing
- Assign the property and call `SaveChanges`: the value is stored for the request's language, and
  other languages are untouched. A `null` means "not supplied"; values that came from a fallback are
  never written back as a translation.
- `multiLingual.For(entity).Set("fr", p => p.Name, …)` writes other languages in the same save;
  `multiLingual.For(entity).Clear("fr")` removes a stored translation.
- An entity and its translations are saved atomically, including under retrying execution strategies
  (`EnableRetryOnFailure`). A failed save leaves the change tracker as it was, so it can be retried.
- Synchronous `SaveChanges` is supported and never blocks on asynchronous work.

### Languages and HTTP
- `multiLingual.Languages` enforces the rules: validated, normalised and immutable codes; exactly one active
  default; a language with translations cannot be deleted until they are purged.
- `UseMultiLingual()` resolves `Accept-Language` (quality-weighted, with fallback to the default) and
  sets `Content-Language` and `Vary: Accept-Language`.
- `MapLanguageEndpoints()` for managing languages; `MultiLingualExceptionHandler` answers the
  library's exceptions with problem details (a missing language resource is a 404, a request that
  uses an unknown language a 400, a broken rule a 409).
- `AddAcceptLanguageParameter()` documents `Accept-Language` in OpenAPI (net10.0).
- `UseMultiLingual()` also sets `CultureInfo.CurrentUICulture` to the resolved language (and, opted in
  with `SetCurrentCulture`, `CurrentCulture`); `multiLingual.ApplyUiCulture()` does the same outside the middleware.

### Localized messages
- `AddJsonLocalization()` serves `IStringLocalizer<T>` from `Resources/{language}.json`: nested
  objects become dotted keys, and a message missing in the requested language falls back exactly as
  content does — parent language, default language, then the base language.
- The injected localizer reads the scope's current language, so it answers in the request's
  language in exception handlers and background jobs too; the factory's follows `CurrentUICulture`,
  for framework code such as validation messages.
- Files are checked at startup and reloaded when they change.
- The library's own problem details can be translated in the same files, under
  `MultiLingual.Problems.*`.

### Running several instances
- `SynchronizeLanguagesThroughDistributedCache()` shares language changes between instances through
  any `IDistributedCache` (Redis, SQL Server, …), so every instance sees one within seconds.

### Maintenance
- `PurgeOrphanedTranslationsAsync()` removes translations left behind by deletes that bypass
  `SaveChanges` — `ExecuteDelete`, database cascades, raw SQL.

### MongoDB
- `services.AddMultiLingual().UseMongoDb().Build()` — over an `IMongoDatabase` the application
  registers, a connection string and database name, or a factory for one database per tenant.
- Translations live in one collection, identified by a unique compound index on
  `(EntityName, EntityId, PropertyName, LanguageCode)` that a hosted service creates at startup;
  its leading fields are what every read filters on, so reads need no index of their own. Languages
  live in a collection where the code IS `_id`.
- `[MultiLingual]` properties are unmapped from the class map, so they are never stored on the
  entity's own document — except in base-language mode, where that field is the base language's
  value.
- Ids come from the driver's own mapping (`[BsonId]`, the class map, its conventions). An `ObjectId`
  the driver has not assigned yet counts as no key, so saving an un-inserted document is refused
  rather than storing its translations under `000000000000000000000000`.
- `store.WithSession(session)`, with `ITranslationWriter.WithStore`, puts a document and its
  translations in one transaction. That needs a replica set or a sharded cluster; against a
  standalone `mongod` each write stands alone.
- No change tracker to hook, so application code localizes after its own queries and saves through
  `IMultiLingualManager` — and filtering or sorting on translated values in the database stays an
  EF Core feature.

### Dapper
- `services.AddMultiLingual().UseDapper(sp => new SqlConnection(cs), migrateSchema: true).Build()`.
  The connection factory's runtime type selects the dialect — SQL Server, PostgreSQL or SQLite —
  and `DapperOptions` configures table and schema names, or an explicit dialect for a wrapped
  connection.
- The tables are the ones the EF Core provider maps — same names, lengths, composite primary key,
  restricting foreign key and index names — so one database serves either provider. Column lengths
  come from the same Core constants both providers use, so the two cannot drift.
- `migrateSchema: true` adds a hosted service that creates those tables at startup if they are
  absent; `DapperSchema.Script(dialect)` returns the same DDL for a migrations folder, and
  `DapperSchema.EnsureCreatedAsync(connection)` runs it from a deployment step. Every statement is
  conditional, so it is safe on every boot — but it only ever CREATEs, and will not migrate a table
  whose shape has changed. Off by default.
- Upserts are `INSERT ... ON CONFLICT` on PostgreSQL and SQLite, `MERGE ... WITH (HOLDLOCK)` on SQL
  Server; a batch is folded to one outcome per natural key first, so the later row wins and a
  `null` value removes the row rather than storing a null.
- `store.WithTransaction(transaction)`, with `ITranslationWriter.WithStore`, puts an entity and its
  translations in one transaction; an application that registers a scoped `IDbTransaction` gets that
  automatically. Without one, a multi-row write takes a transaction of its own for the duration.
- Identifiers are quoted in their declared casing on every engine, so PostgreSQL does not fold them
  to lower case and lose sight of the EF Core provider's tables.
- Keys come from Core's convention (`[Key]`, `Id`, `{Type}Id`) — Dapper maps plain objects, so there
  is nothing better to read.
- No change tracker to hook, so application code localizes after its own queries and saves through
  `IMultiLingualManager` — and filtering or sorting on translated values in the database stays an
  EF Core feature.
- `samples/SampleApp.Dapper` is the EF Core sample's API over this provider, endpoint for endpoint,
  on its own database beside it. It is also where the unit of work is shown: one transaction per
  request, so a row and its translations commit or roll back together.

### Extending
- `ITranslationStore` and `ILanguageStore` for other backends, with contract test suites a provider
  must pass; `ITranslationWriter` for the steps of a save; `IEntityKeyAccessor` for key discovery;
  `ILanguageChangeSignal` for other ways to share language changes. See `docs/adding-a-provider.md`.

### Dashboard
- A Nuxt 4 single-page client in `clients/dashboard`, built on the Nuxt UI dashboard template: a
  Languages page over `MapLanguageEndpoints()`, and a Content page that lists the sample's entities
  in any language, creates and deletes them, and edits every field of each, one language at a time.
  Nitro proxies the API, so no CORS setup is needed.

### Aspire
- `aspire/DotNetBoost.MultiLingual.AppHost` starts PostgreSQL (with pgweb), MongoDB (with Mongo
  Express), all three sample APIs and the dashboard from one `dotnet run` (or `aspire run`),
  injecting each connection string and every dashboard URL. The Dapper sample takes a second
  database on the same PostgreSQL server, so its schema and the EF Core one can be compared in
  pgweb. SQL Server and SQLite are written out in full next to it, commented.
- `aspire/DotNetBoost.MultiLingual.ServiceDefaults`: OpenTelemetry over OTLP (Npgsql's traces and
  metrics included), `/health` with a `DbContext` check and `/alive`, service discovery and
  resilient `HttpClient` defaults.
- The sample runs on PostgreSQL instead of SQLite, with a bounded retry-on-failure strategy and a
  case-insensitive (`ILIKE`) product search.

### Known limitations
Single-column keys only, no `AddDbContextPool`, and SQL Server compatibility level 130 or higher.
`docs/limitations.md` lists them all, with the reasons.

[Unreleased]: https://github.com/dotnetboost/multilingual/compare/v1.0.0-preview.4...HEAD
[1.0.0-preview.4]: https://github.com/dotnetboost/multilingual/compare/v1.0.0-preview.3...v1.0.0-preview.4
[1.0.0-preview.3]: https://github.com/dotnetboost/multilingual/compare/v1.0.0-preview.2...v1.0.0-preview.3
[1.0.0-preview.2]: https://github.com/dotnetboost/multilingual/compare/v1.0.0-preview.1...v1.0.0-preview.2
[1.0.0-preview.1]: https://github.com/dotnetboost/multilingual/releases/tag/v1.0.0-preview.1
