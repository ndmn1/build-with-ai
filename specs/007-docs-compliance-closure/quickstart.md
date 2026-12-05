# Quickstart: verifying feature 007 by hand

Prerequisites: .NET SDK from `backend/global.json`, Docker running, a clean clone of the branch. All
commands run from the repository root unless noted. Scratch files go outside the repository.

## 1. Docs only (SC-010)

```bash
git diff --name-only main...HEAD
```

Expected: only `README.md`, `backend-scaffold-checklist.md`, `docs/**` and `specs/007-docs-compliance-closure/**`.
Nothing under `backend/`, `.github/`, `Dockerfile`, `docker-compose.yml` or `.env.example`.

## 2. DEL-05: README and architecture

1. In a fresh clone, follow README *Prerequisites*, *Getting started* and *Build, test and checks* exactly.
   Expected: the service starts on the documented address; the documented test commands pass.
2. Compare the README configuration tables with every `*Options` class and `appsettings*.json` key.
   Expected: each setting appears once; no row is unknown to the service.
3. Check every relative link in `README.md` and `docs/**/*.md`. Expected: all resolve.
4. Open `docs/architecture.md`. Expected: one whole-system diagram and a key-decisions list linking ADR 0001–0023.

## 3. SEC-04: secrets

```bash
docker run --rm --user "$(id -u):$(id -g)" -v "$PWD:/repo" \
  zricethezav/gitleaks:v8.30.1@sha256:c00b6bd0aeb3071cbcb79009cb16a60dd9e0a7c60e2be9ab65d25e6bc8abbb7f \
  git /repo --redact --verbose --exit-code 1
```

Expected: exit code 0, no findings. Then build the image, export its filesystem into an empty directory
outside the repository and run the same scanner with `dir` instead of `git` over that directory.
Expected: no findings. Read `backend/src/Acme.Ticketing.Api/appsettings*.json`: no secret value.
Compare the table in `docs/operations/secrets.md` with the README's secret-flagged settings: identical.

## 4. INT-08: integrations

```bash
cd backend
dotnet list src/Acme.Ticketing.Domain package
dotnet list src/Acme.Ticketing.Application package
dotnet test tests/Acme.Ticketing.ArchitectureTests -c Release
```

Expected: Domain lists no package; Application lists only the three known packages; 10 architecture tests
pass. Pick one integration in `docs/integrations.md` and trace its interface, folder and unchanged files.

## 5. OPS-04: report

1. Extract the IDs with `Applies?: Yes` from the checklist and the IDs in the report's section tables.
   Expected: identical sets of 54.
2. Read the summary: Pass 54, Partial 0, Pending 0; the Not counted table has 11 rows; 54 + 11 = 65.
3. Pick five rows: each named file exists and each named test class exists and passes.
4. Run the standard checks and compare with the evidence table:

```bash
cd backend
dotnet restore --locked-mode
dotnet format --verify-no-changes
dotnet build -c Release
dotnet test -c Release --filter "Category!=Performance" --collect:"XPlat Code Coverage" --results-directory TestResults
```

Expected: 0 warnings; all tests pass; line coverage on Domain + Application at least 80 %.
