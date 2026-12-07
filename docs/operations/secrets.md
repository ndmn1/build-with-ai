# Secrets

For the person who deploys and runs the service. It says which settings are secrets, where a deployed
environment gets them, how to change one, and what the service does when one is wrong. It is the
evidence for checklist item `SEC-04`; the recorded runs are in the
[compliance report](../compliance-report.md#evidence-runs-feature-007).

## What counts as a secret

A secret is a setting whose value would let someone read data or act as the service or as a user if it
leaked: a database password, a provider API key, a token signing key. Everything else the service reads
(timeouts, limits, URLs, claim names) is ordinary configuration and may live in `appsettings.json`.
The full list of settings is in the README [Configuration](../../README.md#configuration) section; its
**Secret** column marks the seven below and no others.

## The secrets

| Setting | Environment variable | Used for | Where the value comes from | Deployed |
|---|---|---|---|---|
| `Database:ConnectionString` | `Database__ConnectionString` | PostgreSQL connection, including the password | Local: user secrets. Deployed: the platform's secret store | Required |
| `Payments:ApiKey` | `Payments__ApiKey` | Bearer key for the payment provider (`Http` provider only) | Local: user secrets or `.env` (`Payments__ApiKey`). Deployed: the platform's secret store | Required while `Payments:Provider` is `Http`, which every deployed environment needs |
| `Cache:Redis:ConnectionString` | `Cache__Redis__ConnectionString` | Redis connection of the read cache, including its password (feature 011) | Local: user secrets or `.env` (`Cache__Redis__ConnectionString`). Deployed: the platform's secret store | Required only while `Cache:Enabled` is `true` with provider `Redis`; never in `appsettings*.json` |
| `Messaging:RabbitMq:ConnectionString` | `Messaging__RabbitMq__ConnectionString` | RabbitMQ connection (`amqp://user:pass@host:5672/vhost`) of the event relay and consumers (feature 012) | Local: user secrets or `.env` (`Messaging__RabbitMq__ConnectionString`; the password is `RABBITMQ_PASSWORD`). Deployed: the platform's secret store | Required only while `Messaging:Enabled` is `true` with provider `RabbitMq`; never in `appsettings*.json` |
| `Notifications:Email:Smtp:Password` | `Notifications__Email__Smtp__Password` | SMTP relay password (feature 012) | Local: empty for Mailpit; a real relay's password from user secrets. Deployed: the platform's secret store | Required only while `Notifications:Email:Smtp:Username` is set; never in `appsettings*.json` |
| `Live:Backplane:ConnectionString` | `Live__Backplane__ConnectionString` | Redis connection of the SignalR backplane, separate from the cache's (feature 012) | Local: user secrets or `.env`. Deployed: the platform's secret store | Required only while `Live:Backplane:Provider` is `Redis`; never in `appsettings*.json` |
| `Authentication:Schemes:Bearer:SigningKeys` | none | Local development tokens made by `dotnet user-jwts` | Local: user secrets, written by `dotnet user-jwts` | **Never present when deployed**: startup refuses it |

The SNS SMS sender has no secret setting: it reads AWS credentials from the default credential chain (an instance or task role, or variables a secret store injects), never from a setting.

A deployed environment validates tokens against the identity provider's published keys
(`Authentication:Schemes:Bearer:Authority`), so it holds no signing key at all.

## How a deployed environment supplies them

The service reads its settings from environment variables, using `__` for the section separator. The
contract is therefore the same for every platform: **the platform's secret store fills the
environment variables above before the process starts**. AWS Secrets Manager is the chosen target store
(configuration decision `SEC03`); the same contract holds for any other store that can inject
environment variables (Kubernetes secrets, a CI/CD variable store, a parameter store). The service
contains no secrets-manager client; that keeps the secret out of the process's own code and logs.

- No `appsettings.Staging.json` or `appsettings.Production.json` exists. A deployed environment starts
  from `appsettings.json`, which holds no secret, and the environment variables on top of it.
- `.env` and `.env.example` are **local only**. They feed Docker Compose (the local PostgreSQL password)
  and, optionally, a developer's `Payments__ApiKey`. `.env` is git-ignored; `.env.example` holds only
  a placeholder compose password and an empty key. Neither is copied into the container image: the
  build context is an allow-list (`backend/Dockerfile.dockerignore`) that sends only `backend/src` and the
  build settings files.
- The Dockerfile sets no secret. The only settings files in the image are `appsettings.json` and
  `appsettings.Development.json`, which hold none; the image reads everything else from the environment at
  run time.

## Rotating a secret

The settings are read once, when the process starts (`IOptions`, validated at startup; nothing
re-reads them while running). A new value therefore reaches a running copy only after the copy
restarts:

1. Create the new value (new database password, new provider key, new Redis, RabbitMQ or SMTP password) and keep the old one valid.
2. Update the secret in the store.
3. Restart the copies one at a time (a rolling restart) and watch `/health/ready` return `200` on each
   before the next.
4. When no copy runs with the old value, revoke it.

Between steps 2 and 3 a copy that has not restarted keeps using the old value, which is why the old
value stays valid until the end.

## What the service does when one is wrong

Every check below runs at startup and stops the service with a message that names the setting, never
its value. Each has a test in
[StartupValidationTests](../../backend/tests/Acme.Ticketing.IntegrationTests/Configuration/StartupValidationTests.cs).

| Wrong value | Result | Test |
|---|---|---|
| `Database:ConnectionString` empty | Startup fails naming `Database:ConnectionString` | `Startup_fails_naming_the_invalid_setting` |
| `Payments:ApiKey` empty while the `Http` provider is used (it is the only one allowed in Staging and Production) | Startup fails naming `Payments:ApiKey` | `Startup_fails_naming_an_invalid_authentication_setting` |
| `Payments:Provider` empty or `Simulated` in Staging or Production | Startup fails naming `Payments:Provider` | same |
| `Authentication:Schemes:Bearer:SigningKeys` present outside Development and Testing | Startup fails naming `SigningKeys` | same |
| `Authentication:Schemes:Bearer:RequireHttpsMetadata` false, or `Authority` not `https`, outside Development and Testing | Startup fails naming the key | same |
| `Cache:Redis:ConnectionString` empty while the cache is enabled with the `Redis` provider | Startup fails naming `Cache:Redis:ConnectionString` | `A_missing_redis_connection_string_stops_the_start_and_names_the_key` |
| `Cache:Redis:ConnectionString` present but not a valid connection string | Startup fails naming the key and never repeating the value | `An_unparseable_redis_connection_string_is_refused_without_repeating_it` |
| `Messaging:RabbitMq:ConnectionString` empty while events are on with the `RabbitMq` provider | Startup fails naming `Messaging:RabbitMq:ConnectionString` | `MessagingOptionsValidatorTests` (unit) |
| `Notifications:Email:Smtp:Password` empty while `Username` is set | Startup fails naming `Notifications:Email:Smtp:Password` | `NotificationOptionsValidatorTests` (unit) |
| `Live:Backplane:ConnectionString` empty while the backplane is `Redis` | Startup fails naming `Live:Backplane:ConnectionString` | `LiveOptionsValidatorTests` (unit) |
| `Database:ApplyMigrationsOnStartup` true in Production | Startup fails naming it | `Startup_fails_when_migrations_would_be_applied_in_production` |

None of the three new messages repeats a value: the options are validated by messages that name the key only (`OptionRules`), and the options are logged without the secrets.

**A secret in a committed file** is not refused by the running service (which cannot see the repository) but is caught by two checks that run in every pipeline: the architecture test
[CommittedSecretsTests](../../backend/tests/Acme.Ticketing.ArchitectureTests/CommittedSecretsTests.cs), which fails if any `appsettings*.json` holds a value for any of the six secret settings other than the signing key (the signing key is covered by the startup refusal above), and the gitleaks history scan of the `security` job. The `security` job also fails if the three messaging secret names carry a value in a committed
file other than the placeholders of `.env.example` (`SEC-08`).

**Not detected:** a value that is present but wrong or a placeholder (for example the `change-me`
password of `.env.example`, or a key that the provider has revoked). The service only checks that a
secret is present, or absent where it must be. A wrong database password shows up as `/health/ready`
returning `503`; a wrong provider key shows up as a logged "provider refused the API key" error and
failed payments. Detecting placeholders would need a code change and is listed in
[Known gaps](../compliance-report.md#known-gaps-and-follow-ups).

## Evidence that no secret is stored

The [compliance report](../compliance-report.md#evidence-runs-feature-007) records, with tool, version,
result and date:

- a **history scan** of the whole git history with gitleaks (pinned by tag and digest, the same scanner
  and command as the `security` job of the CI pipeline);
- an **image scan**: the container image was built, its filesystem exported and scanned with the same
  scanner. This one is run **locally**; the pipeline's `image` job only builds the image and checks the
  user is not root, so it does not yet scan the image (a follow-up in the report);
- a **settings-file check**: `appsettings.json` and `appsettings.Development.json` hold no value for a
  key whose name suggests a secret.

## What is verified now and what waits for a deployed environment

Verified now (see the report): the three scans above, the list of secret settings against the README,
and each startup check by its test.

Waits for the first deployed environment, a Phase 3 item: reading the two values from a real secret
store, and exercising a rotation end to end. No such environment exists yet, so this document describes
the contract and does not claim that it has been run against AWS Secrets Manager.
