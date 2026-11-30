# Contract: Service configuration (changes in 002)

**Feature**: 002-tenancy-auth-audit

Adds to and removes from [001 configuration.md](../../001-foundation-events-crud/contracts/configuration.md).
All keys bind to typed options validated at startup; an invalid value stops the service with a
message naming the key (`CB-04`). "Dev/Test" means the `Development` and `Testing` environments.

## Removed

| Key | Why |
|---|---|
| `Tenancy:DefaultTenantId` | The organizer now comes from the credential (FR-124). The value became the `Default organizer` row. A leftover value is ignored. |

## Authentication (framework section, research R23)

| Key | Type | Required | Default | Validation | Secret? |
|---|---|---|---|---|---|
| `Authentication:Schemes:Bearer:Authority` | URI | outside Dev/Test | — | absolute `https` URI outside Dev/Test | no |
| `Authentication:Schemes:Bearer:ValidAudiences` | string[] | **yes** | `["acme-ticketing-api"]` | at least one non-empty value | no |
| `Authentication:Schemes:Bearer:ValidIssuer` | string | no | from the provider's metadata | — | no |
| `Authentication:Schemes:Bearer:RequireHttpsMetadata` | bool | no | `true` | must be `true` outside Dev/Test | no |
| `Authentication:Schemes:Bearer:SigningKeys` | array | no | — | **forbidden** outside Dev/Test | **yes**: written to user secrets by `dotnet user-jwts` |

`appsettings.Development.json` sets `ValidIssuer: dotnet-user-jwts`. Each developer's signing key
lives only in their user secrets.

## Identity claims (research R25)

| Key | Type | Default | Validation |
|---|---|---|---|
| `Identity:Claims:UserId` | string | `sub` | non-empty |
| `Identity:Claims:DisplayName` | string | `name` | non-empty |
| `Identity:Claims:Tenant` | string | `tenant_id` | non-empty |
| `Identity:Claims:Roles` | string | `role` | non-empty |
| `Identity:ClockSkewSeconds` | int | 60 | 0–300 |

## Rate limiting (research R32)

| Key | Type | Default | Validation |
|---|---|---|---|
| `RateLimiting:Authenticated:PermitLimit` | int | 100 | 1–100 000 |
| `RateLimiting:Authenticated:WindowSeconds` | int | 60 | 1–3 600 |
| `RateLimiting:Anonymous:PermitLimit` | int | 30 | 1–100 000 |
| `RateLimiting:Anonymous:WindowSeconds` | int | 60 | 1–3 600 |

Changes apply on restart (US5-5).

## CORS (research R33)

| Key | Type | Default | Validation |
|---|---|---|---|
| `Cors:AllowedOrigins` | string[] | `[]` | each an absolute `http`/`https` origin with no path, query or trailing slash, or `*` |
| `Cors:AllowCredentials` | bool | `false` | `*` in `AllowedOrigins` with `true` → startup fails, naming both keys |
| `Cors:PreflightMaxAgeSeconds` | int | 600 | 0–86 400 |

## Deployed environment example

```text
Authentication__Schemes__Bearer__Authority=https://login.example.com/realms/acme
Authentication__Schemes__Bearer__ValidAudiences__0=acme-ticketing-api
Identity__Claims__Roles=roles
Cors__AllowedOrigins__0=https://portal.acme.example
```
