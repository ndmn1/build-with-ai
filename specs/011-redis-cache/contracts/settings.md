# Contract: settings

**Feature**: 011-redis-cache | Rules: spec FR-1104, FR-1109, FR-1114, FR-1118, FR-1119 | Decisions: research R106, R109

Section `Cache`, bound to typed options and validated at start (`ValidateOnStart`). A wrong value stops
startup with a message that names the setting. While the cache is off, only `Cache:Enabled` is read.

| Key | Env variable | Default | Rule when `Enabled` is true | Secret |
|---|---|---|---|---|
| `Cache:Enabled` | `Cache__Enabled` | `false` | boolean | no |
| `Cache:Provider` | `Cache__Provider` | `Redis` | `Redis` or `Memory` | no |
| `Cache:TtlSeconds` | `Cache__TtlSeconds` | `300` | integer 1–86400 | no |
| `Cache:OperationTimeoutMilliseconds` | `Cache__OperationTimeoutMilliseconds` | `200` | integer 10–5000 | no |
| `Cache:EpochCheckSeconds` | `Cache__EpochCheckSeconds` | `2` | integer 1–60 | no |
| `Cache:Breaker:FailuresBeforeOpen` | `Cache__Breaker__FailuresBeforeOpen` | `5` | integer 1–100 | no |
| `Cache:Breaker:OpenSeconds` | `Cache__Breaker__OpenSeconds` | `15` | integer 1–600 | no |
| `Cache:Redis:ConnectionString` | `Cache__Redis__ConnectionString` | none | required and parseable when provider is `Redis` | **yes** |

## Startup messages (examples)

| Situation | Message names |
|---|---|
| `Cache:Enabled` is `maybe` | `Cache:Enabled` |
| `Cache:TtlSeconds` is `0`, `-5`, empty or `abc` | `Cache:TtlSeconds` |
| `Cache:OperationTimeoutMilliseconds` is `0` | `Cache:OperationTimeoutMilliseconds` |
| Provider `Redis`, no connection string | `Cache:Redis:ConnectionString` (required) |
| Provider `Redis`, connection string that cannot be parsed | `Cache:Redis:ConnectionString` (not valid); **the value is never repeated** |
| Provider `Postgres` | `Cache:Provider` (allowed: Redis, Memory) |

## Behaviour

- **Off** (default, or `Cache:Enabled=false`): the decorators are not used, no Redis client is created, no
  other `Cache:*` key is required, and the service behaves as before this feature (FR-1114).
- **On, provider `Redis`, cache unreachable at start**: the service starts (the connection is made in the
  background) and falls back to the database until the cache answers (FR-1109).
- **On, provider `Memory`**: allowed in any environment; logs one warning at start outside Development that it
  is correct for a single running copy only (R104).
- The connection string is a secret (`SEC-04`): user secrets or the git-ignored `.env` locally, a secret store
  when deployed, never in `appsettings*.json`, never in logs, never in a startup message (FR-1118, spec
  User Story 4.4). It is added to `docs/operations/secrets.md` with its supply route, rotation and startup check.

## Local setup (FR-1119)

`.env.example` adds `REDIS_PASSWORD`, `REDIS_PORT=6379`, `Cache__Enabled=true`, `Cache__Provider=Redis` and
`Cache__Redis__ConnectionString=` (a placeholder with the example password). `docker compose up -d` starts
Redis next to PostgreSQL. The README configuration table lists every key above.
