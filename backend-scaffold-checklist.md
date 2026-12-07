# Backend Project Scaffold Checklist

## 1. Codebase setup

### CB-01 — Has the code base initialized

**Requirement details:** Repository with the solution / projects for the selected language and framework (L01–L03). Runtime / SDK version pinned. Builds and runs with one command.

**Example (baseline profile: C# / ASP.NET Core):**

```text
dotnet new sln -n Acme.Orders
global.json pins the .NET SDK (LTS)
dotnet build && dotnet run --project src/Acme.Orders.Api
```

**How to verify:** Fresh clone builds and starts with the README commands.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-02 — Has codebase structure / conventions

**Requirement details:** Projects / folders follow the A01 architecture. Dependency direction is documented. Naming conventions (files, classes, endpoints, DB tables) are written in the README.

**Example (baseline profile: C# / ASP.NET Core):**

```text
src/Acme.Orders.Api → Application → Domain
src/Acme.Orders.Infrastructure → Application, Domain
tests/Acme.Orders.UnitTests, tests/Acme.Orders.IntegrationTests
Domain references no framework or database package.
```

**How to verify:** README 'Project structure' tree matches the repository.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-03 — Has dependencies registration

**Requirement details:** One composition root. Each layer / module exposes a single registration method; the entry point only calls these.

**Example (baseline profile: C# / ASP.NET Core):**

```text
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApi();
```

**How to verify:** Program.cs contains no individual service registrations.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-04 — Has typed, validated configuration

**Requirement details:** Settings bound to typed classes and validated at startup; the app fails fast on missing / invalid values.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddOptions<DatabaseOptions>()
  .BindConfiguration("Database")
  .ValidateDataAnnotations()
  .ValidateOnStart();
```

**How to verify:** Removing a required setting stops startup with a clear message.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-05 — Has sensitive data / credentials configured outside the source code (local)

**Requirement details:** No secrets in source, appsettings or Dockerfiles. Local secrets come from DEV02; a placeholder example file documents every key.

**Example (baseline profile: C# / ASP.NET Core):**

```text
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;..."
.env (git-ignored) for Docker Compose
.env.example → POSTGRES_PASSWORD=<change-me>
```

**How to verify:** .gitignore contains .env; secret scan finds nothing.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-06 — Has code format configured

**Requirement details:** Formatter (T06) with shared settings; CI fails when code is not formatted.

**Example (baseline profile: C# / ASP.NET Core):**

```text
.editorconfig (indent, naming rules, var usage)
dotnet format --verify-no-changes
```

**How to verify:** CI format step passes; an unformatted change fails it.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-07 — Has lint check

**Requirement details:** Static analysis (T07) enabled for all projects; warnings treated as errors; strict null checking per L04.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Directory.Build.props:
<Nullable>enable</Nullable>
<AnalysisLevel>latest-recommended</AnalysisLevel>
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>
```

**How to verify:** dotnet build reports 0 warnings.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### CB-08 — Has central package / version management

**Requirement details:** Dependency versions defined in one place and locked.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Directory.Packages.props with <ManagePackageVersionsCentrally>true</...>
packages.lock.json committed; CI restores with --locked-mode
```

**How to verify:** No version attribute in individual project files.

**Level:** SHOULD  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 2. API

### API-01 — Has a sample CRUD API endpoint

**Requirement details:** One complete resource (first module in A02) with Create, Get by ID, List, Update, Delete going through every layer, with tests. It is the reference pattern for all future features.

**Example (baseline profile: C# / ASP.NET Core):**

```text
POST   /api/v1/products
GET    /api/v1/products/{id}
GET    /api/v1/products?page=1&pageSize=20
PUT    /api/v1/products/{id}
DELETE /api/v1/products/{id}
```

**How to verify:** All five operations pass integration tests.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-02 — Has API versioning configured

**Requirement details:** Versioning per API02; version reported in responses; deprecated versions return Deprecation / Sunset headers.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddApiVersioning(o => {
  o.DefaultApiVersion = new ApiVersion(1, 0);
  o.ReportApiVersions = true;
}).AddApiExplorer(o => o.GroupNameFormat = "'v'V");
Route: /api/v{version:apiVersion}/products
```

**How to verify:** /api/v1/... works; response has api-supported-versions header.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-03 — Has an API documentation page with versioning

**Requirement details:** OpenAPI document per API version (API05), with security scheme and error responses. UI has a version selector. UI disabled in Production unless approved.

**Example (baseline profile: C# / ASP.NET Core):**

```text
/swagger → dropdown 'v1', 'v2'
/openapi/v1.json, /openapi/v2.json
Bearer security scheme + ProblemDetails responses documented
```

**How to verify:** Docs page lists every endpoint of each version.

**Level:** MUST  
**Triggered by:** API01 = "REST" / "REST + gRPC"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-04 — Has validation on requests

**Requirement details:** Every request DTO validated (API06) before reaching business logic; failures return 400 in the standard error format with field errors. Business rules are also enforced in the domain.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public class CreateProductValidator : AbstractValidator<CreateProductRequest> {
  public CreateProductValidator() {
    RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
    RuleFor(x => x.Price).GreaterThan(0);
  }
}
```

**How to verify:** Invalid request → 400 with 'errors.name'.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-05 — Has the same response format for ALL successful requests

**Requirement details:** Every successful response WITH A JSON BODY uses the API03 format, produced by a shared helper / filter, not hand-built per endpoint. 201 Created uses the format and adds a Location header. Exceptions (no envelope): 204 No Content, 304 Not Modified, HEAD, redirects (302 / 307), file / stream downloads, and health endpoints.

**Example (baseline profile: C# / ASP.NET Core):**

```text
200 / 201 →
{
  "data": { "id": "0190...", "name": "Coffee" },
  "meta": { "page": 1, "pageSize": 20, "total": 135 }
}
DELETE /api/v1/products/{id} → 204, no body
GET /api/v1/files/{id}/download → 302 Location: <pre-signed URL>
```

**How to verify:** Contract test checks every JSON success response has the same shape; 204 responses have no body.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-06 — Has the same error response format for ALL scenarios

**Requirement details:** Validation (400), 401, 403, 404 (including unknown routes), 405, 409, 412, 415, 429 and 500 all return the API04 format with traceId and correlationId — including errors raised by middleware (auth, routing, rate limiter).

**Example (baseline profile: C# / ASP.NET Core):**

```text
{
  "type": "https://errors.acme.com/validation",
  "title": "Validation failed",
  "status": 400,
  "traceId": "00-4bf9...",
  "correlationId": "c-7f3a...",
  "errors": { "name": ["Name is required"] }
}
services.AddProblemDetails(); app.UseStatusCodePages();
JwtBearer OnChallenge / OnForbidden write ProblemDetails
```

**How to verify:** Tests hit each status code and assert the same JSON shape.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-07 — Has a centralized error handler for all exceptions

**Requirement details:** One global handler maps exception types to status codes, logs once with correlation ID, and hides stack traces / SQL / internal messages outside Development.

**Example (baseline profile: C# / ASP.NET Core):**

```text
class GlobalExceptionHandler : IExceptionHandler
  NotFoundException   → 404
  ConflictException   → 409
  ValidationException → 400
  anything else       → 500 "An unexpected error occurred"
app.UseExceptionHandler();
```

**How to verify:** Thrown test exception → 500 safe body + one error log entry.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-08 — Has mapping objects between layers

**Requirement details:** Request DTO → command → entity → response DTO using A03. Entities are never returned from the API.

**Example (baseline profile: C# / ASP.NET Core):**

```text
[Mapper]
public partial class ProductMapper {
  public partial ProductResponse ToResponse(Product product);
  public partial Product ToEntity(CreateProductRequest request);
}
```

**How to verify:** No domain entity type appears in OpenAPI schemas.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** Request DTO → command and entity → response DTO use the A03 mapper. Command → entity goes through domain factory / behaviour methods (e.g. `Event.Create`, `event.Update`) so invariants are enforced; generated mappers never construct or mutate entities (constitution v1.1.0, principle I).

---

### API-09 — Has pagination, filtering & sorting

**Requirement details:** Collection endpoints use API08 paging with default page size 20, max 100, stable order (tie-break on ID). Filters / sort fields are allow-listed; unknown fields return 400.

**Example (baseline profile: C# / ASP.NET Core):**

```text
GET /api/v1/products?page=2&pageSize=20&sort=-createdAt&status=active
pageSize=500 → 400 (max 100)
sort=password → 400
```

**How to verify:** Tests cover max page size and unknown sort field.

**Level:** MUST  
**Triggered by:** API07.PAG = Yes OR API07.FLT = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-10 — Has idempotency for high-impact operations

**Requirement details:** Endpoints such as payment or booking creation accept an Idempotency-Key header. Key + request hash + response stored (24h default). Replay returns the stored response; same key with a different body returns 422; concurrent duplicate returns 409.

**Example (baseline profile: C# / ASP.NET Core):**

```text
POST /api/v1/bookings
Idempotency-Key: 7f3c2a9e-...
→ second identical call returns the same 201 body without creating a new booking
```

**How to verify:** Tests cover replay, mismatched body and concurrent duplicate.

**Level:** MUST  
**Triggered by:** API07.IDEM = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-11 — Has rate limiting

**Requirement details:** Limits per user / client (IP for anonymous) from configuration; 429 with Retry-After in the standard error format.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddRateLimiter(o => o.AddFixedWindowLimiter("default", l => {
  l.PermitLimit = 100; l.Window = TimeSpan.FromMinutes(1);
}));
```

**How to verify:** Test exceeds the limit and receives 429.

**Level:** MUST  
**Triggered by:** API07.RATE = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-12 — Has CORS configured

**Requirement details:** Explicit allowed origins from configuration; never 'any origin' with credentials.

**Example (baseline profile: C# / ASP.NET Core):**

```text
"Cors": { "AllowedOrigins": ["https://app.acme.com"] }
policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
```

**How to verify:** Request from an unlisted origin gets no CORS headers.

**Level:** MUST  
**Triggered by:** API07.CORS = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-13 — Has HTTPS, security headers and request limits

**Requirement details:** HTTPS redirect + HSTS outside Development; X-Content-Type-Options: nosniff; Cache-Control: no-store on authenticated responses; max request body size and request timeout configured.

**Example (baseline profile: C# / ASP.NET Core):**

```text
app.UseHsts(); app.UseHttpsRedirection();
Kestrel Limits.MaxRequestBodySize = 1_048_576 (1 MB)
services.AddRequestTimeouts(o => o.DefaultPolicy = new() { Timeout = TimeSpan.FromSeconds(30) });
```

**How to verify:** Oversized body → 413; headers present in integration test.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-14 — Has RESTful resource design

**Requirement details:** Resources are nouns, plural, using the API10 naming style; nesting only for real ownership (max 2 levels); no verbs in paths except explicit actions that are not CRUD; IDs in the path, filters in the query string.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Good:
  GET  /api/v1/products
  GET  /api/v1/orders/{orderId}/items
  POST /api/v1/orders/{orderId}/cancel   (action)
  GET  /api/v1/product-categories?parentId=12
Bad:
  GET  /api/v1/getProducts
  POST /api/v1/product/delete?id=5
  GET  /api/v1/ProductCategories
```

**How to verify:** Route review of the OpenAPI document: no verbs, plural nouns, one naming style.

**Level:** MUST  
**Triggered by:** API01 = "REST" / "REST + gRPC"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-15 — Has correct HTTP methods and status codes

**Requirement details:** GET and HEAD are safe; PUT and DELETE are idempotent; PATCH updates part of a resource. Success codes follow the table in the example. Errors use the API-06 format. Never return 200 with an error in the body. 405 responses include an Allow header.

**Example (baseline profile: C# / ASP.NET Core):**

```text
GET    /products        → 200 (list)
GET    /products/{id}   → 200 | 404
POST   /products        → 201 + Location: /api/v1/products/{id} | 400 | 409
PUT    /products/{id}   → 200 | 204 | 404 | 409 | 412
PATCH  /products/{id}   → 200 | 204 | 404 | 409
DELETE /products/{id}   → 204 | 404
Async job accepted       → 202 + Location: /api/v1/jobs/{jobId}
```

**How to verify:** Integration tests assert status code and Location header for every sample CRUD operation.

**Level:** MUST  
**Triggered by:** API01 = "REST" / "REST + gRPC"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### API-16 — Has the OpenAPI contract as the source of truth

**Requirement details:** The spec is written first in api/openapi.yaml and reviewed like code. Server interfaces / DTOs are generated from it. The envelope (API-05) and ProblemDetails (API-06) are shared schemas reused by every operation. CI fails if the implemented API and the spec differ.

**Example (baseline profile: C# / ASP.NET Core):**

```text
api/openapi.yaml
  components/schemas: ProductResponse, Envelope, ProblemDetails
  every operation: 4XX/5XX → $ref '#/components/responses/Problem'
NSwag / openapi-generator generates DTOs at build time
CI: oasdiff breaking api/openapi.yaml <generated spec> → fail on difference
```

**How to verify:** Changing an endpoint without updating the spec fails CI.

**Level:** MUST  
**Triggered by:** API01 = "REST" / "REST + gRPC" AND API09 = "Contract-first (OpenAPI spec written first)"  
**Applies?:** No  
**Notes / evidence:** API09 = Code-first (contract-first deferred for time).

---

## 3. Security & identity

### SEC-01 — Has authentication configured

**Requirement details:** Authentication per I01. With 'Pluggable', JWT bearer is configured from settings (authority, audience) so any OIDC provider can be plugged in; production must set a concrete provider. All endpoints require authentication by default.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddAuthentication().AddJwtBearer(o => {
  o.Authority = config["Auth:Authority"];
  o.Audience  = config["Auth:Audience"];
});
Local dev tokens: dotnet user-jwts create --role admin
```

**How to verify:** No token → 401; expired / wrong-audience token → 401.

**Level:** MUST  
**Triggered by:** I01 ≠ "No user login"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### SEC-02 — Has authorization configured

**Requirement details:** Authorization per I02: fallback policy requires an authenticated user; permissions defined as constants in one place; one policy per permission; handlers check resource ownership / tenant.

**Example (baseline profile: C# / ASP.NET Core):**

```text
o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
public static class Permissions { public const string ProductsWrite = "products:write"; }
app.MapPost(...).RequireAuthorization(Permissions.ProductsWrite);
```

**How to verify:** Missing permission → 403; another user's resource → 404.

**Level:** MUST  
**Triggered by:** I02 ≠ "None (public API)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### SEC-03 — Has service-to-service authentication

**Requirement details:** I03 mechanism for trusted callers, credentials from the secret store, least-privilege scopes.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Client credentials token with scope 'orders.read' validated by a separate policy
```

**How to verify:** Call without service credentials → 401.

**Level:** MUST  
**Triggered by:** I03 ≠ "Not needed"  
**Applies?:** Deferred (Phase 2)  
**Notes / evidence:** Planned after Phase 1 core items are complete.

---

### SEC-04 — Has secrets outside source code in deployed environments

**Requirement details:** Deployed environments read secrets from SEC03; config files for Staging / Production contain no secret values.

**Example (baseline profile: C# / ASP.NET Core):**

```text
builder.Configuration.AddSecretsManager(...) // AWS Secrets Manager
appsettings.Production.json has no passwords or keys
```

**How to verify:** Repository and image scan find no secrets.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** See [docs/compliance-report.md](docs/compliance-report.md) — SEC-04 row

---

### SEC-05 — Has sensitive data masked in logs

**Requirement details:** Passwords, tokens, Authorization headers and personal data fields are never logged in clear text; request / response bodies are not logged by default.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Serilog destructuring policy masks Password, Email, CardNumber
HTTP logging excludes Authorization and Cookie headers
```

**How to verify:** Test logs an object with an email; output shows '***'.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### SEC-06 — Has tenant isolation

**Requirement details:** Tenant taken from a validated token claim (never a client header); every query, cache key, file path and background job is scoped to the tenant.

**Example (baseline profile: C# / ASP.NET Core):**

```text
modelBuilder.Entity<Product>().HasQueryFilter(p => p.TenantId == _tenant.Id);
tenant_id claim → ITenantContext (scoped)
```

**How to verify:** Tenant A cannot read, update or list tenant B data.

**Level:** MUST  
**Triggered by:** I04 ≠ "No"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### SEC-07 — Has audit trail

**Requirement details:** Audit events (actor, action, entity, entity ID, time, outcome, correlation ID) written in the same transaction; append-only.

**Example (baseline profile: C# / ASP.NET Core):**

```text
SaveChangesInterceptor writes AuditEvent rows for Product create / update / delete
```

**How to verify:** Integration test finds the audit row after an update.

**Level:** MUST  
**Triggered by:** SEC04 = "Yes"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### SEC-08 — Has dependency & secret scanning

**Requirement details:** CI checks vulnerable packages and leaked secrets; High / Critical findings fail the build (production security gate).

**Example (baseline profile: C# / ASP.NET Core):**

```text
dotnet list package --vulnerable --include-transitive
gitleaks GitHub Action
Dependabot weekly updates
```

**How to verify:** CI fails on a known vulnerable package.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 4. Data & persistence

### DAT-01 — Has a persistence library with base operations

**Requirement details:** Shared data-access base offering GetById, paged List, Add, Update, Delete and Exists, plus a unit of work for saving; all methods accept a cancellation token. Feature-specific queries live in feature repositories.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public interface IRepository<T> where T : Entity {
  Task<T?> GetByIdAsync(Guid id, CancellationToken ct);
  Task<PagedResult<T>> ListAsync(PageRequest page, CancellationToken ct);
  void Add(T entity); void Update(T entity); void Remove(T entity);
}
public interface IUnitOfWork { Task<int> SaveChangesAsync(CancellationToken ct); }
```

**How to verify:** Sample CRUD uses the base operations; unit tests mock IRepository<T>.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DAT-02 — Has provider-neutral database configuration

**Requirement details:** Database provider chosen by configuration (D01); provider-specific code is isolated in Infrastructure.

**Example (baseline profile: C# / ASP.NET Core):**

```text
"Database": { "Provider": "PostgreSQL", "ConnectionString": "" }
Provider switch → UseNpgsql(...) / UseSqlServer(...)
```

**How to verify:** Changing Provider in config needs no code change outside Infrastructure.

**Level:** SHOULD  
**Triggered by:** D01 = "Provider-neutral (PostgreSQL by default)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DAT-03 — Has database migrations

**Requirement details:** Migrations (D03) in source control; applied by a separate step, never automatically at startup in Production; backward compatible.

**Example (baseline profile: C# / ASP.NET Core):**

```text
dotnet ef migrations add InitialCreate -o Persistence/Migrations
dotnet ef migrations bundle → run in deploy pipeline before rollout
```

**How to verify:** Integration tests apply all migrations to an empty database.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DAT-04 — Has entity base conventions

**Requirement details:** Base entity with D04 ID, D06 audit columns (filled automatically), D05 delete strategy and D07 concurrency token.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public abstract class Entity {
  public Guid Id { get; init; } = Guid.CreateVersion7();
  public DateTimeOffset CreatedAt { get; set; }
  public string CreatedBy { get; set; } = "";
  public uint RowVersion { get; set; } // concurrency
}
```

**How to verify:** Stale update → 409; audit fields filled on insert / update.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DAT-05 — Has database constraints

**Requirement details:** Primary keys, foreign keys, unique indexes, NOT NULL and max lengths defined in mappings and present in migrations.

**Example (baseline profile: C# / ASP.NET Core):**

```text
builder.Property(p => p.Name).HasMaxLength(200).IsRequired();
builder.HasIndex(p => p.Sku).IsUnique();
```

**How to verify:** Duplicate SKU insert → 409 from DB constraint.

**Level:** MUST  
**Triggered by:** D01 ≠ "MongoDB" / "DynamoDB"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DAT-06 — Has development seed data

**Requirement details:** Idempotent seeder that runs only in Development / tests.

**Example (baseline profile: C# / ASP.NET Core):**

```text
if (app.Environment.IsDevelopment()) await DevDataSeeder.SeedAsync(db);
```

**How to verify:** Running the seeder twice changes nothing.

**Level:** SHOULD  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 5. Background work & integrations

### INT-01 — Has background worker configured

**Requirement details:** Worker per B01 with a sample job: own DI scope per run, correlation ID in logs, retry limit, stops cleanly on shutdown.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public class CleanupWorker(IServiceScopeFactory f, ILogger<CleanupWorker> log) : BackgroundService {
  protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
    while (await timer.WaitForNextTickAsync(stoppingToken)) { using var scope = f.CreateScope(); ... }
  }
}
```

**How to verify:** Worker logs a run; app shuts down within the timeout.

**Level:** MUST  
**Triggered by:** B01 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### INT-02 — Has queue / messaging adapter

**Requirement details:** Publisher / consumer behind an application interface (B02). Message envelope: messageId, correlationId, type, version, occurredAt. Idempotent consumer, dead-letter queue, local emulator.

**Example (baseline profile: C# / ASP.NET Core):**

```text
IMessagePublisher.PublishAsync(new ProductCreated(id), ct) → SqsMessagePublisher
LocalStack SQS in docker-compose.yml
```

**How to verify:** Same message delivered twice is processed once.

**Level:** MUST  
**Triggered by:** B02 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** Promoted from Deferred (Phase 2) on 2026-12-05; delivered by feature 012.

---

### INT-03 — Has integration to external system

**Requirement details:** Typed HTTP client behind an interface: base URL / credentials from config, timeout, retry only for safe calls, circuit breaker, provider errors mapped to application errors. Fake implementation for tests.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddHttpClient<IPaymentGateway, PaymentGatewayClient>(c =>
  c.BaseAddress = new Uri(config["Payment:BaseUrl"]!))
  .AddStandardResilienceHandler();
```

**How to verify:** Integration test with a fake server covers success, error and timeout.

**Level:** MUST  
**Triggered by:** B03 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### INT-04 — Has cache adapter

**Requirement details:** Cache behind an interface (B04); explicit TTL on every entry; key format {module}:{entity}:{id}; invalidated on write.

**Example (baseline profile: C# / ASP.NET Core):**

```text
await cache.GetOrCreateAsync($"products:{id}", ct => repo.GetByIdAsync(id, ct),
  new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(5) });
Redis via AddStackExchangeRedisCache
```

**How to verify:** Update invalidates the cached value.

**Level:** MUST  
**Triggered by:** B04 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** Promoted from Deferred (Phase 2) on 2026-12-05; delivered by feature 011.

---

### INT-05 — Has object storage adapter

**Requirement details:** IFileStorage interface with B05 implementation; private buckets; downloads via short-lived pre-signed URLs after authorization; upload size / type checks.

**Example (baseline profile: C# / ASP.NET Core):**

```text
IFileStorage.UploadAsync(stream, key, ct) → S3FileStorage
MinIO / LocalStack S3 in docker-compose.yml
```

**How to verify:** User cannot get a URL for another user's file.

**Level:** MUST  
**Triggered by:** B05 ≠ "None"  
**Applies?:** Deferred (Phase 2)  
**Notes / evidence:** Planned after Phase 1 core items are complete.

---

### INT-06 — Has notification adapter

**Requirement details:** INotificationSender per channel (B06), sent from a background job, templates outside code, failures retried without blocking the request.

**Example (baseline profile: C# / ASP.NET Core):**

```text
INotificationSender.SendAsync(new EmailMessage(to, "OrderConfirmed", model), ct)
Mailpit as local SMTP in docker-compose.yml
```

**How to verify:** Request succeeds even when the provider is down.

**Level:** SHOULD  
**Triggered by:** B06 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** Promoted from Deferred (Phase 2) on 2026-12-05; delivered by feature 012.

---

### INT-07 — Has real-time support

**Requirement details:** B07 endpoint authenticated; events filtered by user / tenant; backplane when running more than one instance.

**Example (baseline profile: C# / ASP.NET Core):**

```text
app.MapHub<NotificationsHub>("/hubs/notifications").RequireAuthorization();
```

**How to verify:** Client receives only its own events.

**Level:** MUST  
**Triggered by:** B07 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** Promoted from Deferred (Phase 2) on 2026-12-05; delivered by feature 012.

---

### INT-08 — Has cloud integrations behind application interfaces

**Requirement details:** Cloud SDKs (B08) used only in Infrastructure, behind interfaces; local emulator endpoints in Development.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Application: IFileStorage, IMessagePublisher
Infrastructure: S3FileStorage, SqsMessagePublisher (AWSSDK.*)
Development: ServiceURL = http://localhost:4566 (LocalStack)
```

**How to verify:** Application project has no cloud SDK reference.

**Level:** MUST  
**Triggered by:** B08 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** See [docs/compliance-report.md](docs/compliance-report.md) — INT-08 row

---

## 6. Observability

### OBS-01 — Has logging service interface

**Requirement details:** Application code logs only through the logging interface; the provider (O01) is configured once at startup. Structured message templates, no string interpolation.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public class ProductService(ILogger<ProductService> logger) {
  logger.LogInformation("Product {ProductId} created", product.Id);
}
Serilog configured only in Program.cs
```

**How to verify:** No direct provider / console calls outside startup.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### OBS-02 — Has correlation ID in every log

**Requirement details:** Middleware reads the O03 header or generates one, adds it to the log scope, returns it in the response, forwards it on outbound HTTP calls and messages, and includes it in error responses.

**Example (baseline profile: C# / ASP.NET Core):**

```text
X-Correlation-ID: c-7f3a... (request) → same value in response header
using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
CorrelationIdDelegatingHandler adds the header to HttpClient calls
```

**How to verify:** Test: ID sent in request appears in response header and log entries.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### OBS-03 — Has structured JSON logs

**Requirement details:** JSON log output outside Development with standard fields: timestamp, level, message, correlationId, traceId, userId, environment, version. Framework noise at Warning.

**Example (baseline profile: C# / ASP.NET Core):**

```text
{"@t":"2026-11-02T08:15:00Z","@l":"Information","@mt":"Product {ProductId} created","ProductId":"0190...","CorrelationId":"c-7f3a..."}
```

**How to verify:** Sample log line in README shows all fields.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### OBS-04 — Has health checks

**Requirement details:** Health endpoints per O04: liveness (process only) and readiness (database and other dependencies). Detailed output only for internal callers.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddHealthChecks().AddNpgSql(connectionString, tags: ["ready"]);
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") });
```

**How to verify:** Database down → /health/ready 503, /health/live 200.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### OBS-05 — Has tracing & metrics

**Requirement details:** O02 instrumentation for incoming HTTP, outgoing HTTP and database calls; exporter configured by settings.

**Example (baseline profile: C# / ASP.NET Core):**

```text
services.AddOpenTelemetry()
  .WithTracing(t => t.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter())
  .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddRuntimeInstrumentation());
```

**How to verify:** One request shows a trace with HTTP + DB spans.

**Level:** MUST  
**Triggered by:** O02 ≠ "None for now"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### OBS-06 — Has graceful shutdown & cancellation

**Requirement details:** Cancellation token passed through every async call; shutdown timeout configured; in-flight work completes or stops safely.

**Example (baseline profile: C# / ASP.NET Core):**

```text
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
.editorconfig: dotnet_diagnostic.CA2016.severity = error
```

**How to verify:** Build fails if a cancellation token is not forwarded.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

## 7. Testing & quality

### TST-01 — Has a framework for writing unit tests with mocks

**Requirement details:** Unit test project(s) with T01 + T02 and sample tests for the CRUD service (success + each business rule).

**Example (baseline profile: C# / ASP.NET Core):**

```text
[Fact]
public async Task Create_WhenSkuExists_ReturnsConflict() {
  var repo = Substitute.For<IProductRepository>();
  repo.ExistsBySkuAsync("SKU-1", Arg.Any<CancellationToken>()).Returns(true);
  var result = await new ProductService(repo, ...).CreateAsync(request, default);
  result.Error.Should().Be(ProductErrors.DuplicateSku);
}
```

**How to verify:** dotnet test runs the sample unit tests green.

**Level:** MUST  
**Triggered by:** T04.UNIT = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### TST-02 — Has unit test coverage report

**Requirement details:** Coverage collected on every test run and published as an HTML report / CI artifact; minimum threshold enforced if selected (T05).

**Example (baseline profile: C# / ASP.NET Core):**

```text
dotnet test --collect:"XPlat Code Coverage"
reportgenerator -reports:**/coverage.cobertura.xml -targetdir:coverage-report
CI uploads coverage-report/ as artifact
```

**How to verify:** Coverage report is available after each CI run.

**Level:** MUST  
**Triggered by:** T05 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### TST-03 — Has integration tests

**Requirement details:** Integration tests start the real app with T03 dependencies and cover CRUD, authentication, error format and migrations.

**Example (baseline profile: C# / ASP.NET Core):**

```text
public class ProductsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
ApiFactory : WebApplicationFactory<Program> + PostgreSqlContainer (Testcontainers)
```

**How to verify:** Integration tests pass in CI.

**Level:** MUST  
**Triggered by:** T04.INT = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### TST-04 — Has authorization tests

**Requirement details:** For each protected endpoint: no token → 401, missing permission → 403, other user's / tenant's resource → 404.

**Example (baseline profile: C# / ASP.NET Core):**

```text
[Theory] over all sample endpoints with anonymous / reader / other-tenant clients
```

**How to verify:** All three cases covered for the sample CRUD.

**Level:** MUST  
**Triggered by:** I02 ≠ "None (public API)"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### TST-05 — Has architecture tests

**Requirement details:** Tests enforce the dependency rules from CB-02.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Types.InAssembly(typeof(Product).Assembly).ShouldNot().HaveDependencyOn("Microsoft.EntityFrameworkCore").GetResult().IsSuccessful.Should().BeTrue();
```

**How to verify:** Adding a forbidden reference fails the test.

**Level:** MUST  
**Triggered by:** T04.ARCH = Yes  
**Applies?:** Yes  
**Notes / evidence:** —

---

### TST-06 — Has end-to-end smoke tests

**Requirement details:** Smoke tests for critical journeys against a deployed environment.

**Example (baseline profile: C# / ASP.NET Core):**

```text
smoke/products.http or Playwright API tests run after deployment
```

**How to verify:** Smoke tests run in the pipeline after deploy.

**Level:** SHOULD  
**Triggered by:** T04.E2E = Yes  
**Applies?:** Deferred (Phase 3)  
**Notes / evidence:** Optional; needs a deployed environment. OPS items may be delivered as docs only.

---

## 8. Build & delivery

### DEL-01 — Has a reproducible local development environment

**Requirement details:** One command starts all selected local dependencies (DEV01) — only services that were selected in Project Choices.

**Example (baseline profile: C# / ASP.NET Core):**

```text
docker compose up -d → postgres:17 (+ redis / localstack / mailpit only if selected)
dotnet run --project src/Acme.Orders.Api
```

**How to verify:** New developer runs the API using only the README.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DEL-02 — Has the Docker image after a successful build

**Requirement details:** DEV03 image built only after build + tests pass: multi-stage, minimal pinned base image, non-root user, no secrets, .dockerignore, tagged with commit SHA.

**Example (baseline profile: C# / ASP.NET Core):**

```text
FROM mcr.microsoft.com/dotnet/sdk:<LTS> AS build
...
FROM mcr.microsoft.com/dotnet/aspnet:<LTS>
USER app
CI: docker build -t acme-orders:${GITHUB_SHA} . (needs: build-test)
```

**How to verify:** CI produces a tagged image; container runs as non-root.

**Level:** MUST  
**Triggered by:** DEV03 ≠ "None"  
**Applies?:** Yes  
**Notes / evidence:** —

---

### DEL-05 — Has README and architecture docs

**Requirement details:** README: prerequisites, run, test, configuration table, project structure. docs/architecture.md with a diagram and key decisions (ADRs).

**Example (baseline profile: C# / ASP.NET Core):**

```text
README.md sections: Prerequisites · Run locally · Tests · Configuration · Project structure
docs/adr/0001-use-postgresql.md
```

**How to verify:** README steps work on a clean machine.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** See [docs/compliance-report.md](docs/compliance-report.md) — DEL-05 row

---

## 9. Production readiness

### OPS-01 — Has deployment & migration strategy

**Requirement details:** Migrations run as a separate step before rollout; rollout gated by health checks; rollback documented.

**Example (baseline profile: C# / ASP.NET Core):**

```text
deploy job: migrate (bundle) → deploy → wait /health/ready → done; rollback = previous image tag
```

**How to verify:** Failed deploy can be rolled back.

**Level:** MUST  
**Triggered by:** P03 ≠ "Prototype / proof of concept"  
**Applies?:** Deferred (Phase 3)  
**Notes / evidence:** Optional; needs a deployed environment. OPS items may be delivered as docs only.

---

### OPS-02 — Has backup & restore plan

**Requirement details:** Backup frequency, retention and restore steps defined and tested once.

**Example (baseline profile: C# / ASP.NET Core):**

```text
RDS automated backups 7 days; restore steps in docs/runbooks/restore.md
```

**How to verify:** Restore tested once.

**Level:** MUST  
**Triggered by:** P03 ≠ "Prototype / proof of concept"  
**Applies?:** Deferred (Phase 3)  
**Notes / evidence:** Optional; needs a deployed environment. OPS items may be delivered as docs only.

---

### OPS-03 — Has alerts & runbooks

**Requirement details:** Alerts for error rate, latency and health; each critical alert links to a runbook.

**Example (baseline profile: C# / ASP.NET Core):**

```text
Alert: 5xx > 2% for 5 min → runbook docs/runbooks/high-error-rate.md
```

**How to verify:** Alert list and runbooks exist.

**Level:** SHOULD  
**Triggered by:** P03 ≠ "Prototype / proof of concept"  
**Applies?:** Deferred (Phase 3)  
**Notes / evidence:** Optional; needs a deployed environment. OPS items may be delivered as docs only.

---

### OPS-04 — Has compliance report from the AI

**Requirement details:** docs/compliance-report.md lists every applicable checklist item with status, files and tests.

**Example (baseline profile: C# / ASP.NET Core):**

```text
| ID | Result | Files | Tests |
| API-06 | Done | src/Acme.Orders.Api/Errors/GlobalExceptionHandler.cs | ErrorFormatTests.cs |
```

**How to verify:** Report covers every item with Applies? = Yes.

**Level:** MUST  
**Triggered by:** Always  
**Applies?:** Yes  
**Notes / evidence:** See [docs/compliance-report.md](docs/compliance-report.md) — OPS-04 row

---
