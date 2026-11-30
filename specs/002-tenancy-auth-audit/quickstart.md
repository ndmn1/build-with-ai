# Quickstart: validating Multi-Tenancy, Authentication, Authorization and Audit Trail

**Feature**: 002-tenancy-auth-audit

This guide shows that the feature works end to end once it is implemented. Rules are in
[contracts/](contracts/), entities in [data-model.md](data-model.md). Commands run from `backend/`.
The setup from [001 quickstart](../001-foundation-events-crud/quickstart.md) section 1 (Compose,
connection string in user secrets) is assumed.

## 1. Start and get local credentials (US1-6, FR-105, SC-108: under 10 minutes)

```bash
dotnet run --project src/Acme.Ticketing.Api      # Development: migrates, seeds demo organizers + events
```

In a second terminal, create one token per role (organizer IDs from data-model.md):

```bash
DEFAULT=0193f1d2-0000-7000-8000-000000000001
SECOND=0193f1d2-0000-7000-8000-000000000002
SUSPENDED=0193f1d2-0000-7000-8000-000000000003
jwt() { dotnet user-jwts create --project src/Acme.Ticketing.Api --audience acme-ticketing-api \
          --name "$1" --role "$2" --claim tenant_id="$3" --claim "name=$4" --valid-for 8h --output token; }
ADMIN=$(jwt ada organizer-admin $DEFAULT "Ada Lovelace")
MANAGER=$(jwt max event-manager $DEFAULT "Max Manager")
DOOR=$(jwt dora door-staff $DEFAULT "Dora Door")
OTHER=$(jwt bob organizer-admin $SECOND "Bob Other")
SUSP=$(jwt sam organizer-admin $SUSPENDED "Sam Suspended")
```

Open `http://localhost:5080/swagger`, click **Authorize**, paste `$ADMIN`, and run
`GET /api/v1/events`: 200 with the ten sample events.

## 2. Authentication (US1)

| Request | Expected |
|---|---|
| `curl -i localhost:5080/api/v1/events` | 401 ProblemDetails, `WWW-Authenticate: Bearer`, `X-Correlation-ID` |
| same with `-H "Authorization: Bearer $ADMIN"` | 200 |
| token with a changed last character | 401 |
| `dotnet user-jwts create ... --audience other-api` token | 401 |
| `dotnet user-jwts create ... --expires-on <past time>` token | 401 |
| `curl -i localhost:5080/health/live` and `/health/ready` (no token) | 200 |
| `POST /api/v1/events` as `$ADMIN`, then GET it | `createdBy` = `ada` |

## 3. Organizer isolation (US2, SC-101)

1. `POST /api/v1/events` as `$OTHER`; note the ID. Send also `-H "X-Tenant-Id: $DEFAULT"`,
   `?tenantId=$DEFAULT` and `"tenantId": "<DEFAULT>"` in the body: the event still belongs to the
   second organizer.
2. As `$ADMIN`: `GET`, `PUT`, `DELETE` that ID → 404 each; `GET /api/v1/events` doesn't list it
   and `meta.totalCount` is unchanged.
3. As `$SUSP`: any event operation → 403.
4. Reactivate and suspend again with the SQL in `docs/operations/organizers.md` while the service
   runs: the next `$SUSP` request returns 200, then 403 again, with no restart (US2-5).
5. A token with no `tenant_id`, or with `tenant_id=not-a-guid` → 403 (US2-4).

## 4. Roles (US3)

Walk the permission table in [contracts/security-http.md](contracts/security-http.md) with
`$ADMIN`, `$MANAGER` and `$DOOR`: door staff get 200 on GET and 403 on POST/PUT/DELETE; managers
get 403 on `GET /api/v1/audit-records`. A token whose only role is `guest` → 403 everywhere
(US3-4). As `$DOOR`, `PUT` an event of the second organizer → 403 (never 404), and `PUT` a
non-existent ID → 403 too (US3-5).

## 5. Audit trail (US4)

1. As `$ADMIN`: create an event, update its title, delete it.
2. `GET /api/v1/audit-records?itemType=event&itemId=<id>` as `$ADMIN` → three records, newest
   first: `event.deleted`, `event.updated` (with the `title` change), `event.created`; each with
   `actor.id = ada`, `actor.name = Ada Lovelace` and the correlation ID returned by that request
   (SC-110: one filtered request answers "who changed this").
3. A `PUT` with a stale `version` → 409, and no new record appears.
4. `?sort=occurredAt` → 400. `$OTHER` listing audit records sees none of these records.
5. Append-only storage (SC-104), in `psql`:
   `UPDATE audit_records SET action = 'x';`, `DELETE FROM audit_records;` and
   `TRUNCATE audit_records;` each fail with `audit records are append-only`.

## 6. Rate limiting (US5)

Restart with low limits: `dotnet run --project src/Acme.Ticketing.Api -- --RateLimiting:Authenticated:PermitLimit=3 --RateLimiting:Anonymous:PermitLimit=2`.

- Four quick `GET /api/v1/events` as `$ADMIN` → the fourth is 429 with `Retry-After`; at the same
  time `$MANAGER` still gets 200 (SC-105).
- Three quick anonymous requests → the third is 429 (not 401). A request with an invalid token
  counts as anonymous.
- `/health/live` called 50 times → always 200.

## 7. CORS (US6)

Restart with `--Cors:AllowedOrigins:0=https://portal.example.test`.

```bash
curl -i -X OPTIONS localhost:5080/api/v1/events -H "Origin: https://portal.example.test" \
  -H "Access-Control-Request-Method: GET" -H "Access-Control-Request-Headers: authorization"
```

→ `Access-Control-Allow-Origin: https://portal.example.test`. Same with
`Origin: https://evil.example.test` → no `Access-Control-*` header (SC-106).
Start with `--Cors:AllowedOrigins:0=* --Cors:AllowCredentials=true` → the service exits naming
`Cors:AllowedOrigins` / `Cors:AllowCredentials` (US6-4).

## 8. Fail-fast settings

| Start with | Result |
|---|---|
| `ASPNETCORE_ENVIRONMENT=Production` and no `Authentication:Schemes:Bearer:Authority` | exits naming the key (FR-102) |
| `Production` with `SigningKeys` present | exits: local signing keys are Development/Testing only (FR-105) |
| `RateLimiting:Anonymous:PermitLimit=0` | exits naming the key |

## 9. Migration keeps feature 001 data (US2-6, SC-109)

On a database created by feature 001 (before this feature's migration), with events:
`dotnet ef database update` → `organizers` holds `Default organizer` (Active) plus one row for any
other organizer ID found in `events`; every event is still returned to a token for its organizer.
`MigrationTests` automates this.

## 10. Automated checks (what CI runs)

```bash
dotnet format --verify-no-changes
dotnet build -c Release                                   # 0 warnings
dotnet test -c Release --filter "Category!=Performance"   # unit, integration, architecture
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "FullyQualifiedName~AuthorizationMatrixTests"
dotnet test tests/Acme.Ticketing.IntegrationTests -c Release --filter "Category=Performance"   # SC-107, SC-110, local
dotnet ef migrations has-pending-model-changes --project src/Acme.Ticketing.Infrastructure --startup-project src/Acme.Ticketing.Api
```

Expected: all pass; Domain + Application line coverage ≥ 80 %; the authorization matrix covers every
protected endpoint (SC-102).

## 11. Compliance

`docs/compliance-report.md` lists `SEC-01`, `SEC-02`, `SEC-06`, `SEC-07`, `TST-04`, `API-11`,
`API-12` as Pass and completes `API-03`, `API-06` and `TST-03`, each with implementing files and
covering tests.
