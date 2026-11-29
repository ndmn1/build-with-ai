# Contract: Service configuration

**Feature**: 001-foundation-events-crud

Settings an operator or developer supplies. All are bound to typed options and validated at
startup (`CB-04`, FR-004). An invalid or missing required value stops the service with a message
that names the key. Environment variables use `__` as the separator (for example
`Database__ConnectionString`).

| Key | Type | Required | Default | Validation | Secret? |
|---|---|---|---|---|---|
| `Database:Provider` | enum | no | `PostgreSql` | Only `PostgreSql` is supported in 001 | no |
| `Database:ConnectionString` | string | **yes** | — | non-empty | **yes**: user secrets locally, secret store when deployed |
| `Database:ApplyMigrationsOnStartup` | bool | no | `false` (`true` in `appsettings.Development.json`) | must be `false` in Production | no |
| `Tenancy:DefaultTenantId` | GUID | **yes** | value in `appsettings.json` | non-empty GUID | no |
| `RequestLimits:MaxRequestBodySizeBytes` | long | no | 1048576 | 1 024 – 104 857 600 | no |
| `RequestLimits:TimeoutSeconds` | int | no | 30 | 1 – 300 | no |
| `ApiDocs:Enabled` | bool | no | `false` (docs are always on in Development) | — | no |
| `OpenTelemetry:OtlpEndpoint` | URI | no | — (export off) | absolute URI when set | no |
| `OpenTelemetry:ServiceName` | string | no | `acme-ticketing-api` | non-empty | no |
| `HealthChecks:InternalNetworks` | string[] (CIDR) | no | `["127.0.0.1/32", "::1/128"]` | valid CIDR | no |
| `ForwardedHeaders:Enabled` | bool | no | `false` | — | no |
| `ForwardedHeaders:KnownNetworks` | string[] (CIDR) | when `ForwardedHeaders:Enabled` is `true` | — | valid CIDR; at least one entry when enabled | no |
| `HttpsRedirection:HttpsPort` | int | no | — (uses the server's HTTPS endpoint if it has one; otherwise no redirect and a startup warning) | 1 – 65 535 when set | no |
| `Logging:Masking:PropertyNames` | string[] | no | Password, Secret, Token, Authorization, Cookie, Email, Phone, CardNumber | — | no |
| `Serilog:*` | Serilog settings | no | set in code; overrides allowed | — | no |

A deployed instance behind a TLS-terminating proxy sets `ForwardedHeaders:Enabled=true`,
`ForwardedHeaders:KnownNetworks` to the proxy's address range and
`HttpsRedirection:HttpsPort=443`, so plain requests are redirected (FR-019). Only
`X-Forwarded-For` and `X-Forwarded-Proto` are read, and only from a proxy in
`ForwardedHeaders:KnownNetworks`; the proxy passes the original `Host` header through. Local `Staging`
runs over plain HTTP leave the port unset, so they are not redirected.

Docker Compose (`.env`, git-ignored; `.env.example` committed):

| Key | Purpose |
|---|---|
| `POSTGRES_USER` | local database user |
| `POSTGRES_PASSWORD` | local database password (secret) |
| `POSTGRES_DB` | local database name |
| `POSTGRES_PORT` | host port (default 5432) |
