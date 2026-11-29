# Architecture Decision Records

Significant decisions for the Acme.Ticketing backend. Each ADR records the context, the decision, the
alternatives and the consequences, and links the files that implement it. The decisions come from
[research.md](../../specs/001-foundation-events-crud/research.md) of feature 001 (IDs `R1`–`R22`).

| Number | Title | Status |
|---|---|---|
| [0001](0001-clean-architecture-and-composition-roots.md) | Clean Architecture and one composition root per layer | Accepted |
| [0002](0002-controllers-over-minimal-apis.md) | Controllers over minimal APIs | Accepted |
| [0003](0003-service-per-resource-without-mediator.md) | One application service per resource, no mediator | Accepted |
| [0004](0004-body-version-optimistic-concurrency.md) | Optimistic concurrency with a version in the request body | Accepted |
| [0005](0005-named-query-filters-for-tenant-and-soft-delete.md) | Named query filters for tenant isolation and soft delete | Accepted |
| [0006](0006-database-provider-switch-and-migrations.md) | One database provider switch and EF Core migrations | Accepted |
| [0007](0007-strict-utc-timestamps.md) | Strict UTC timestamps | Accepted |
| [0008](0008-swashbuckle-with-asp-versioning.md) | Swashbuckle with Asp.Versioning for versioned API docs | Accepted |
| [0009](0009-test-stack-shouldly-archunitnet-respawn.md) | Test stack: xUnit v3, Shouldly, NSubstitute, Testcontainers, Respawn, ArchUnitNET | Accepted |
| [0010](0010-chiseled-image-and-gitleaks-cli.md) | Chiseled non-root container image and gitleaks CLI secret scan | Accepted |

To add an ADR, copy the structure of an existing one, use the next number, and add a row here. When a
decision is replaced, set the old ADR's status to `Superseded by NNNN` instead of deleting it.
