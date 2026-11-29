# 0010. Chiseled non-root container image and gitleaks CLI secret scan

- Status: Accepted
- Date: 2026-11-29
- Feature: 001-foundation-events-crud
- Related: R20, R18; CB-05, CB-06, CB-08, SEC-08, TST-02, DEL-02, OPS-01

## Context

`DEL-02` requires a multi-stage, minimal, non-root image built only after build, tests and scans pass,
and tagged with the commit SHA. `SEC-08` requires dependency and secret scanning in CI, failing on
High or Critical findings. No secret may appear in an image or in source (`CB-05`). The repository is
hosted on GitHub, so CI is GitHub Actions.

## Decision

Container image (`Dockerfile`):

- Build stage: `mcr.microsoft.com/dotnet/sdk:10.0-noble`, pinned by digest. Restore runs first from
  project and lock files only (`--locked-mode`), so the layer is cached until a dependency changes.
- Runtime stage: `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled`, pinned by digest. It has no
  shell and no package manager.
- The container runs as the non-root `app` user and listens on port 8080 (`ASPNETCORE_HTTP_PORTS`).
- No secrets are copied in; settings such as `Database__ConnectionString` come from the environment.
- The commit SHA is passed as `SOURCE_REVISION` and ends up in the informational version (the
  `Version` log field).

CI (`.github/workflows/ci.yml`), on push and pull request:

- `build-test` and `security` run in parallel; `image` has `needs: [build-test, security]`.
- `security`:
  - NuGet audit runs on every restore (`NuGetAuditMode=all`, `NuGetAuditLevel=high`, warnings as
    errors), plus `dotnet list package --vulnerable --include-transitive` failing on High/Critical;
  - secret scan with the gitleaks CLI container (`zricethezav/gitleaks:v8.30.1`, pinned by digest)
    over the full git history (`fetch-depth: 0`), with `--redact` and `--exit-code 1`.
- `image`: `docker build` tagged `acme-ticketing-api:<sha>`, then a check that `docker inspect` reports
  a non-root user. The image is not pushed to a registry until a deployed environment exists
  (Phase 3, OPS-01).
- Dependabot updates NuGet, GitHub Actions, Docker and Docker Compose weekly.

## Alternatives considered

- Alpine base image: the chiseled image is smaller, has no shell or package manager, and is non-root
  by default.
- The gitleaks GitHub Action: it needs a paid licence for organisation repositories; the CLI is MIT.

## Consequences

Positive:

- Small attack surface: no shell, no package manager, no root user.
- Digest pins make builds reproducible; Dependabot proposes digest updates.
- An image is only built from a commit that passed format, build, tests, coverage, vulnerability and
  secret checks.

Negative / trade-offs:

- No shell in the runtime image: `docker exec ... sh` does not work. Debug with `docker debug` or a
  sidecar container, and run health probes from the orchestrator (`/health/live`, `/health/ready`)
  rather than a `HEALTHCHECK` that calls `curl`.
- Digest pins go stale and miss base-image security patches until the Dependabot PR is merged.
- Running gitleaks as a container needs Docker on the runner and a manual version bump in `ci.yml`.
- Scanning the full history on every run gets slower as history grows.

For later features: Phase 3 adds pushing the image to a registry and the deploy step that runs the
`efbundle` artifact ([0006](0006-database-provider-switch-and-migrations.md)).

## Implementation

- [Dockerfile](../../backend/Dockerfile)
- [Dockerfile.dockerignore](../../backend/Dockerfile.dockerignore)
- [ci.yml](../../.github/workflows/ci.yml)
- [dependabot.yml](../../.github/dependabot.yml)
- [Directory.Build.props](../../backend/Directory.Build.props) (NuGet audit, lock files, warnings as errors)
- [Directory.Packages.props](../../backend/Directory.Packages.props)
