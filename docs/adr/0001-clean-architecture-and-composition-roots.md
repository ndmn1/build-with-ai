# 0001. Clean Architecture and one composition root per layer

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R1, R14, R22; A01, P02, L01, L02, CB-01, CB-02, CB-03, DAT-02, TST-05; constitution principle I

## Context

The constitution (principle I) requires Clean Architecture with dependencies pointing inward, a Domain
free of framework and database packages, and one composition root (`A01`, `CB-02`, `CB-03`). The rules
must be enforced by tests, not by review alone (`TST-05`). Later features (and Phase 2 adapters such as
queue, cache and storage) must plug in without reworking existing code.

The runtime is C# on the current LTS (`L01`, `L02`), and CI and developers must build with the same
compiler (`CB-01`).

## Decision

- Target `net10.0`. `global.json` pins SDK `10.0.100` with `rollForward: latestFeature`, so any 10.0.x
  feature band builds (SDK 10.0.404 is used locally) but SDK 11 never does.
- One solution, `Acme.Ticketing.slnx`, with four projects in `backend/src/`: Domain, Application,
  Infrastructure, Api. Three test projects in `backend/tests/`: UnitTests, IntegrationTests, ArchitectureTests.
- Dependencies: Api → Application → Domain, and Infrastructure → Application, Domain.
  - Domain references no package and no other layer.
  - Application holds the abstractions (`Abstractions/`: `IRepository<T>`, `IUnitOfWork`,
    `ITenantContext`, `ICurrentUser`, `ICorrelationContext`). Infrastructure implements them.
  - Provider-specific code (Npgsql, its tracing) lives only in Infrastructure (`DAT-02`, R14).
  - Api has a project reference to Infrastructure, but only `Program.cs` may use it.
- Each layer exposes one registration method: `AddApplication()`, `AddInfrastructure(configuration)`,
  `AddApi()` / `UseApi()`. `Program.cs` calls only these, plus `Build` and `Run`.
- Phase 2 seams are structural (R22): a new capability is an Application interface plus an
  Infrastructure implementation registered in `AddInfrastructure`. No Phase 2 code exists in 001.

## Alternatives considered

- `net11.0`: .NET 11 is STS, which violates `L02`.
- `rollForward: latestMajor`: would let SDK 11 build the solution, which removes the pin.
- The layer structure itself was not open: `A01` and `P02` fix it.

## Consequences

Positive:

- Domain and Application can be unit tested without a database or web host.
- Changing persistence or adding an adapter touches Infrastructure and one registration method.
- Layer violations fail the build pipeline through ArchUnitNET rules, and a source-text test keeps
  `Program.cs` to the layer calls only.

Negative / trade-offs:

- The Api project must reference Infrastructure so `Program.cs` can call `AddInfrastructure`. The
  compiler therefore allows Api code to use Infrastructure types; only the architecture test
  `Api_reaches_infrastructure_only_from_program` stops it.
- The `Program.cs` test matches each line against a fixed list of regular expressions. Any new
  statement (even a harmless one) fails it; put new setup inside the layer methods instead.
- More projects and more indirection than a single-project API.

For later features:

- Feature 002 adds `UseAuthentication()` / `UseAuthorization()` in the slot marked in `UseApi`, not in
  `Program.cs`, and swaps the `ITenantContext` / `ICurrentUser` registrations in `AddInfrastructure`.
- Phase 2 adapters (INT-02, INT-04, INT-05, INT-06, INT-07, SEC-03) follow R22: interface in
  `Application/Abstractions`, implementation and registration in Infrastructure.

## Implementation

- [global.json](../../backend/global.json)
- [Directory.Build.props](../../backend/Directory.Build.props)
- [Acme.Ticketing.slnx](../../backend/Acme.Ticketing.slnx)
- [Program.cs](../../backend/src/Acme.Ticketing.Api/Program.cs)
- [Api DependencyInjection.cs](../../backend/src/Acme.Ticketing.Api/DependencyInjection.cs)
- [Application DependencyInjection.cs](../../backend/src/Acme.Ticketing.Application/DependencyInjection.cs)
- [Infrastructure DependencyInjection.cs](../../backend/src/Acme.Ticketing.Infrastructure/DependencyInjection.cs)
- [Acme.Ticketing.Domain.csproj](../../backend/src/Acme.Ticketing.Domain/Acme.Ticketing.Domain.csproj)
- [Application/Abstractions/](../../backend/src/Acme.Ticketing.Application/Abstractions/)
- [LayerDependencyTests.cs](../../backend/tests/Acme.Ticketing.ArchitectureTests/LayerDependencyTests.cs)
- [CompositionRootTests.cs](../../backend/tests/Acme.Ticketing.ArchitectureTests/CompositionRootTests.cs)
