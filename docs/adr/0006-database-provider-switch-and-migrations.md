# 0006. One database provider switch and EF Core migrations

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R9, R13, R14, R17, R18; D01, D03, DAT-02, DAT-03, CB-04, OPS-01

## Context

The service runs on PostgreSQL, but `D01` / `DAT-02` require that switching the database provider is
an Infrastructure-only change. Schema changes go through ORM migrations (`D03`), and migrations must
never be applied automatically in Production (`DAT-03`). Settings are typed and validated at startup
(`CB-04`).

## Decision

- Settings: `Database:Provider` (default `PostgreSql`) and `Database:ConnectionString`.
- One `switch` in `DatabaseProviderExtensions.UseConfiguredProvider` calls `UseNpgsql`. Only
  PostgreSQL is implemented in 001. Any other value fails options validation at startup with a clear
  message listing the supported values.
- Table and column names are snake_case through `EFCore.NamingConventions`.
- Other code stays provider-neutral:
  - `UnitOfWork` translates Npgsql unique and check violations into `ConflictException` (409);
  - the readiness check is EF Core's `AddDbContextCheck` (R13);
  - database spans come from `Npgsql.OpenTelemetry`, registered in `AddInfrastructure` (R14);
  - the title filter uses `ToLower().Contains(...)`, which translates on every relational provider (R17).
- Migrations live in `Infrastructure/Persistence/Migrations`. `DesignTimeDbContextFactory` lets
  `dotnet ef` build the model with no secret and no connection.
- Applying migrations:
  - Development: `DatabaseInitializerHostedService` applies pending migrations at startup when
    `Database:ApplyMigrationsOnStartup=true`, which only `appsettings.Development.json` sets;
  - Production: options validation rejects `ApplyMigrationsOnStartup=true`;
  - integration tests call `MigrateAsync` on an empty Testcontainers database;
  - CI runs `dotnet ef migrations has-pending-model-changes` and uploads an `efbundle` artifact for
    the future deploy step (OPS-01, Phase 3).

## Alternatives considered

- Implementing SQL Server now: doubles the integration test matrix with no Phase 1 requirement.
- Raw SQL migrations: `D03` chooses ORM migrations.

## Consequences

Positive:

- Provider choice is in one file plus one migrations folder. Architecture tests check that Npgsql is
  referenced only from Infrastructure.
- A model change without a migration fails CI.
- Production cannot migrate itself by accident; the bundle is the deploy-time path.

Negative / trade-offs:

- Only PostgreSQL is tested. A second provider is untested until someone adds it.
- Title search is a scan within one tenant. Acceptable at the SC-005 volume (10 000 rows); revisit
  with a provider-specific index (for example a trigram index) if volumes grow.
- Development startup migrates automatically, so a broken migration shows up when the app starts.

### How to add a provider

1. Add a value to the `DatabaseProvider` enum.
2. Add a `case` in `UseConfiguredProvider` that calls the provider's `Use...` method with its own
   migrations assembly or folder.
3. Generate an initial migration for that provider.
4. Translate the provider's unique and check violation errors in `UnitOfWork` (it currently matches
   `PostgresException` SQL states only).
5. Register the provider's tracing instrumentation in `AddInfrastructure`, if it has one.
6. Run the integration tests against the new provider (`PostgresFixture` and `ApiFactory` use
   PostgreSQL and Respawn's Postgres adapter today).

For later features: every schema change (venues, ticket types, orders) is a new migration created
with `dotnet ef migrations add` in the Infrastructure project.

## Implementation

- [DatabaseProviderExtensions.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/DatabaseProviderExtensions.cs)
- [DatabaseOptions.cs](../../backend/src/Acme.Ticketing.Infrastructure/Options/DatabaseOptions.cs) (options and validator)
- [DatabaseInitializerHostedService.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/DatabaseInitializerHostedService.cs)
- [DesignTimeDbContextFactory.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/DesignTimeDbContextFactory.cs)
- [20261129141951_InitialCreate.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Migrations/20261129141951_InitialCreate.cs)
- [UnitOfWork.cs](../../backend/src/Acme.Ticketing.Infrastructure/Persistence/Repositories/UnitOfWork.cs)
- [Infrastructure DependencyInjection.cs](../../backend/src/Acme.Ticketing.Infrastructure/DependencyInjection.cs)
- [appsettings.Development.json](../../backend/src/Acme.Ticketing.Api/appsettings.Development.json)
- [ci.yml](../../.github/workflows/ci.yml) (pending-model-changes check and migration bundle)
- [MigrationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Persistence/MigrationTests.cs)
- [StartupValidationTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs)
