# 0009. Test stack: xUnit v3, Shouldly, NSubstitute, Testcontainers, Respawn, ArchUnitNET

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R19, R20; T01, T02, T03, T04.ARCH, T05, TST-01, TST-02, TST-03, TST-05

## Context

Configuration fixes xUnit and NSubstitute (`T01`, `T02`), integration tests against a real database in
a container (`T03`), architecture rules as tests (`T04.ARCH`, `TST-05`), and an 80 % line-coverage gate
(`T05`, `TST-02`). It leaves open the assertion library, how the database is reset between tests, and
which architecture-test library to use. Licences matter: FluentAssertions v8 is commercially licensed.

## Decision

- Framework: `xunit.v3` 3.2.2, run through the VSTest runner (`xunit.runner.visualstudio`), so
  `dotnet test` works unchanged. Mocks: NSubstitute. Assertions: Shouldly (MIT).
- Three test projects:
  - `Acme.Ticketing.UnitTests`: domain rules and `EventService` with substituted `IEventRepository`
    and `IUnitOfWork`, and `FakeTimeProvider`. References only Domain and Application.
  - `Acme.Ticketing.IntegrationTests`: `WebApplicationFactory<Program>` +
    `Testcontainers.PostgreSql` 4.17.0 (`postgres:18`).
    - One container per test run (an xUnit v3 assembly fixture), migrated once with `MigrateAsync`.
    - Respawn 7.0.0 empties every table except `__EFMigrationsHistory` before each test.
    - Tests run **serially** (`DisableTestParallelization = true`): a shared database with resets is
      not safe for parallel test classes.
    - The readiness-outage test starts its **own** container on a fixed host port, so stopping it does
      not affect other tests and the connection string survives the restart.
    - A test-only controller, added as an application part, provides "throw", "slow" and "echo body"
      endpoints for the 500, timeout and 413 cases. An in-memory Serilog sink captures logs.
  - `Acme.Ticketing.ArchitectureTests`: the core `TngTech.ArchUnitNET` 0.13.5 package with Shouldly
    asserts (not the xUnit adapter), plus a source-text test of `Program.cs`
    ([0001](0001-clean-architecture-and-composition-roots.md)).
- Coverage: `coverlet.collector` → Cobertura → ReportGenerator (HTML + JSON summary). CI fails when
  Domain + Application line coverage is below 80 %.
- Performance tests (SC-005, 10 000 events) are tagged `Category=Performance` and excluded from CI.

## Alternatives considered

- FluentAssertions: commercial licence since v8.
- NetArchTest: upstream is stale.
- `TngTech.ArchUnitNET.xUnitV3` adapter: R19 allowed the core package with plain asserts if the
  adapter lagged; the core package with Shouldly is what is used.

## Consequences

Positive:

- Integration tests run against the same database engine as production, including migrations,
  constraints and concurrency.
- Each test starts from an empty database, so tests do not depend on order.
- Layer violations and coverage drops fail CI.

Negative / trade-offs:

- Docker must be running to run integration tests locally (it is available on `ubuntu-latest` in CI).
- Serial execution makes the integration suite slower as it grows. Parallelism would need a database
  per test class or per collection.
- `WebApplicationFactory` hosts are per test class (`IClassFixture<ApiFactory>`), so each class pays a
  host start-up.
- The in-memory test server ignores Kestrel limits, which is why the body limit is also enforced by
  middleware (R15).

For later features: authentication tests (the 401/403/404 matrix, `TST-04`) arrive with 002 and reuse
`ApiFactory`; new resources add unit tests for their domain rules and services and integration tests
for their endpoints.

## Implementation

- [Directory.Packages.props](../../backend/Directory.Packages.props) (Testing group)
- [Acme.Ticketing.UnitTests.csproj](../../backend/tests/Acme.Ticketing.UnitTests/Acme.Ticketing.UnitTests.csproj)
- [Acme.Ticketing.IntegrationTests.csproj](../../backend/tests/Acme.Ticketing.IntegrationTests/Acme.Ticketing.IntegrationTests.csproj)
- [Acme.Ticketing.ArchitectureTests.csproj](../../backend/tests/Acme.Ticketing.ArchitectureTests/Acme.Ticketing.ArchitectureTests.csproj)
- [AssemblyInfo.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/AssemblyInfo.cs) (assembly fixture, no parallelization)
- [PostgresFixture.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/PostgresFixture.cs)
- [ApiFactory.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/ApiFactory.cs) (Respawn reset)
- [IntegrationTestBase.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/IntegrationTestBase.cs)
- [TestOnlyController.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/TestOnlyController.cs)
- [InMemoryLogSink.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Infrastructure/InMemoryLogSink.cs)
- [DatabaseOutageTests.cs](../../backend/tests/Acme.Ticketing.IntegrationTests/Health/DatabaseOutageTests.cs)
- [EventServiceTestBase.cs](../../backend/tests/Acme.Ticketing.UnitTests/Application/Events/EventServiceTestBase.cs)
- [LayerDependencyTests.cs](../../backend/tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs)
- [ci.yml](../../.github/workflows/ci.yml) (test, coverage report and 80 % gate)
