# Backend Project Configuration

## 1. Project

| ID  | Question                                    | Options                                                                                                   | Default           | Your Answer | Effective Answer  | Notes | Priority |
| --- | ------------------------------------------- | --------------------------------------------------------------------------------------------------------- | ----------------- | ----------- | ----------------- | ----- | -------- |
| P01 | Describe the product, domain and main users | Free text                                                                                                 | <br>              | <br>        | <br>              | <br>  | Required |
| P02 | Solution / root package name                | Free text                                                                                                 | <br>              | <br>        | <br>              | <br>  | Required |
| P03 | Project stage                               | Prototype / proof of concept; MVP; Production launch; Mature production system; Migration / modernization | <br>              | <br>        | <br>              | <br>  | Required |
| P04 | Expected scale                              | Small / uncertain; Moderate; High traffic; Very high / global; Recommend for me                           | Small / uncertain | <br>        | Small / uncertain | <br>  | Required |

## 2. Language & Runtime

| ID  | Question             | Options                                                                                                                        | Default              | Your Answer | Effective Answer     | Notes | Priority |
| --- | -------------------- | ------------------------------------------------------------------------------------------------------------------------------ | -------------------- | ----------- | -------------------- | ----- | -------- |
| L01 | Programming language | C# / .NET; Java; Kotlin; TypeScript / Node.js; Python; Go; Other                                                               | C# / .NET            | <br>        | C# / .NET            | <br>  | Required |
| L02 | Runtime version      | Current LTS; Current non-LTS release; Specific version                                                                         | Current LTS          | <br>        | Current LTS          | <br>  | Required |
| L03 | Web framework        | ASP.NET Core Web API; Spring Boot; Quarkus; NestJS; Express / Fastify; FastAPI; Django REST Framework; Gin / Echo / chi; Other | ASP.NET Core Web API | <br>        | ASP.NET Core Web API | <br>  | Required |
| L04 | Compiler strictness  | Strict (nullable / strict types + warnings as errors); Default compiler settings                                               | Strict               | <br>        | Strict               | <br>  | Required |

## 3. Architecture

| ID  | Question                                                      | Options                                                                                                                              | Default                 | Your Answer | Effective Answer        | Notes | Priority |
| --- | ------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------ | ----------------------- | ----------- | ----------------------- | ----- | -------- |
| A01 | Application architecture                                      | Layered architecture; Clean Architecture; Modular monolith; Vertical slice; Microservices; Recommend for me                          | Layered architecture    | <br>        | Layered architecture    | <br>  | Required |
| A02 | Modules / main resources to scaffold (first gets sample CRUD) | Free text                                                                                                                            | <br>                    | <br>        | <br>                    | <br>  | Required |
| A03 | Object mapping between layers                                 | Manual mapping; Source-generated mapper (Mapperly / MapStruct); Reflection-based mapper (AutoMapper / ModelMapper); Recommend for me | Source-generated mapper | <br>        | Source-generated mapper | <br>  | Required |

## 4. API

| ID         | Question                                    | Options                                                                                                  | Default              | Your Answer | Effective Answer     | Notes | Priority |
| ---------- | ------------------------------------------- | -------------------------------------------------------------------------------------------------------- | -------------------- | ----------- | -------------------- | ----- | -------- |
| API01      | API style                                   | REST; GraphQL; gRPC; REST + gRPC; Other                                                                  | REST                 | <br>        | REST                 | <br>  | Required |
| API02      | API versioning                              | URL path (/api/v1); Header; Query parameter; Media type                                                  | URL path (/api/v1)   | <br>        | URL path (/api/v1)   | <br>  | Required |
| API09      | API definition approach                     | Code-first (OpenAPI generated from code); Contract-first (OpenAPI spec written first); Recommend for me  | Code-first           | <br>        | Code-first           | <br>  | Required |
| API10      | URL naming style                            | kebab-case; camelCase; snake_case                                                                        | kebab-case           | <br>        | kebab-case           | <br>  | Required |
| API03      | Success response format                     | Standard envelope (data + meta); Plain resource body; Existing contract                                  | Standard envelope    | <br>        | Standard envelope    | <br>  | Required |
| API04      | Error response format                       | ProblemDetails (RFC 9457); Custom error envelope; Existing contract                                      | ProblemDetails       | <br>        | ProblemDetails       | <br>  | Required |
| API05      | API documentation                           | OpenAPI + Swagger UI; OpenAPI + Scalar / ReDoc; OpenAPI + generated clients                              | OpenAPI + Swagger UI | <br>        | OpenAPI + Swagger UI | <br>  | Required |
| API06      | Request validation library                  | Framework built-in validation; FluentValidation; Bean Validation; class-validator / Zod; Pydantic; Other | FluentValidation     | <br>        | FluentValidation     | <br>  | Required |
| API07.PAG  | Pagination                                  | Yes; No                                                                                                  | Yes                  | <br>        | Yes                  | <br>  | Required |
| API07.FLT  | Filtering & sorting                         | Yes; No                                                                                                  | Yes                  | <br>        | Yes                  | <br>  | Required |
| API07.IDEM | Idempotency keys for high-impact operations | Yes; No                                                                                                  | Yes                  | <br>        | Yes                  | <br>  | Required |
| API07.RATE | Rate limiting                               | Yes; No                                                                                                  | Yes                  | <br>        | Yes                  | <br>  | Required |
| API07.CORS | CORS for browser clients                    | Yes; No                                                                                                  | Yes                  | <br>        | Yes                  | <br>  | Required |
| API08      | Pagination style                            | Offset (page / pageSize); Cursor / keyset; Both                                                          | Offset               | <br>        | Offset               | <br>  | Optional |

## 5. Data

| ID  | Question            | Options                                                                                                                                   | Default                     | Your Answer | Effective Answer | Notes | Priority |
| --- | ------------------- | ----------------------------------------------------------------------------------------------------------------------------------------- | --------------------------- | ----------- | ---------------- | ----- | -------- |
| D01 | Database            | Provider-neutral (PostgreSQL by default); PostgreSQL; SQL Server; MySQL / MariaDB; MongoDB; DynamoDB; Other; Recommend for me             | Provider-neutral            | <br>        | Provider-neutral | <br>  | Required |
| D02 | Data access         | ORM (EF Core / JPA / Prisma / SQLAlchemy); SQL-first (Dapper / jOOQ / sqlc); ORM for writes + SQL-first for reads; Document DB SDK; Other | ORM                         | <br>        | ORM              | <br>  | Required |
| D03 | Schema migrations   | ORM migrations; Versioned SQL (Flyway / Liquibase / DbUp); Other                                                                          | ORM migrations              | <br>        | ORM migrations   | <br>  | Required |
| D04 | Entity ID strategy  | UUID v7; UUID v4; ULID; Integer identity                                                                                                  | UUID v7                     | <br>        | UUID v7          | <br>  | Required |
| D05 | Delete strategy     | Hard delete; Soft delete; Per entity                                                                                                      | Hard delete                 | <br>        | Hard delete      | <br>  | Required |
| D06 | Audit columns       | CreatedAt/By + UpdatedAt/By; Timestamps only; None                                                                                        | CreatedAt/By + UpdatedAt/By | <br>        | Same             | <br>  | Required |
| D07 | Concurrency control | Optimistic (row version / ETag); Pessimistic locking; Not needed                                                                          | Optimistic                  | <br>        | Optimistic       | <br>  | Required |

## 6. Identity & Access

| ID  | Question                          | Options                                                                                                    | Default                   | Your Answer | Effective Answer          | Notes | Priority |
| --- | --------------------------------- | ---------------------------------------------------------------------------------------------------------- | ------------------------- | ----------- | ------------------------- | ----- | -------- |
| I01 | Authentication                    | Pluggable JWT / OIDC; Built-in user store; AWS Cognito; Keycloak; Auth0; Microsoft Entra ID; No user login | Pluggable JWT / OIDC      | <br>        | Pluggable JWT / OIDC      | <br>  | Required |
| I02 | Authorization model               | Role-based; Permission / policy-based; Resource-based; Combination; None                                   | Permission / policy-based | <br>        | Permission / policy-based | <br>  | Required |
| I03 | Service-to-service authentication | OAuth2 client credentials; API keys; mTLS; Not needed                                                      | Not needed                | <br>        | Not needed                | <br>  | Optional |
| I04 | Multi-tenancy                     | No; Shared database + tenant column; Schema per tenant; Database per tenant                                | No                        | <br>        | No                        | <br>  | Required |

## 7. Background Work & Integrations

| ID  | Question                    | Options                                                                                         | Default                        | Your Answer | Effective Answer               | Notes | Priority |
| --- | --------------------------- | ----------------------------------------------------------------------------------------------- | ------------------------------ | ----------- | ------------------------------ | ----- | -------- |
| B01 | Background worker           | In-process worker (hosted service); Scheduler library (Hangfire / Quartz); Queue + worker; None | In-process worker              | <br>        | In-process worker              | <br>  | Required |
| B02 | Queue / messaging adapter   | None; AWS SQS / SNS; RabbitMQ; Kafka; Azure Service Bus; Other                                  | None                           | <br>        | None                           | <br>  | Optional |
| B03 | External system integration | Sample HTTP client integration; Specific providers; None                                        | Sample HTTP client integration | <br>        | Sample HTTP client integration | <br>  | Required |
| B04 | Caching                     | None; In-memory; Redis adapter; In-memory + Redis                                               | None                           | <br>        | None                           | <br>  | Optional |
| B05 | Object storage              | None; S3-compatible adapter; Azure Blob; Google Cloud Storage                                   | None                           | <br>        | None                           | <br>  | Optional |
| B06 | Notifications               | None; Email adapter; Email + SMS; Push; Other                                                   | None                           | <br>        | None                           | <br>  | Optional |
| B07 | Real-time                   | None; SignalR / WebSocket; Server-Sent Events                                                   | None                           | <br>        | None                           | <br>  | Optional |
| B08 | Cloud integrations          | AWS-compatible behind interfaces; Azure behind interfaces; GCP behind interfaces; None          | AWS-compatible                 | <br>        | AWS-compatible                 | <br>  | Required |

## 8. Observability

| ID  | Question              | Options                                                                                           | Default              | Your Answer | Effective Answer     | Notes | Priority |
| --- | --------------------- | ------------------------------------------------------------------------------------------------- | -------------------- | ----------- | -------------------- | ----- | -------- |
| O01 | Logging provider      | Serilog; NLog; Framework built-in; Logback / Log4j2; Pino / Winston; structlog; zap / slog; Other | Serilog              | <br>        | Serilog              | <br>  | Required |
| O02 | Tracing & metrics     | OpenTelemetry (OTLP); AWS CloudWatch; Prometheus + Grafana; Datadog; None for now                 | OpenTelemetry        | <br>        | OpenTelemetry        | <br>  | Required |
| O03 | Correlation ID header | X-Correlation-ID; X-Request-ID; W3C traceparent only                                              | X-Correlation-ID     | <br>        | X-Correlation-ID     | <br>  | Required |
| O04 | Health checks         | Liveness + readiness; Single /health endpoint                                                     | Liveness + readiness | <br>        | Liveness + readiness | <br>  | Required |

## 9. Testing & Quality

| ID       | Question                             | Options                                                                                           | Default          | Your Answer | Effective Answer | Notes | Priority |
| -------- | ------------------------------------ | ------------------------------------------------------------------------------------------------- | ---------------- | ----------- | ---------------- | ----- | -------- |
| T01      | Unit test framework                  | xUnit; NUnit; MSTest; JUnit 5; Jest / Vitest; pytest; Go testing; Other                           | xUnit            | <br>        | xUnit            | <br>  | Required |
| T02      | Mocking library                      | NSubstitute; Moq; FakeItEasy; Mockito / MockK; Jest mocks; unittest.mock; gomock / testify; Other | NSubstitute      | <br>        | NSubstitute      | <br>  | Required |
| T03      | Integration test dependencies        | Testcontainers; In-memory fakes; Shared test environment                                          | Testcontainers   | <br>        | Testcontainers   | <br>  | Required |
| T04.UNIT | Unit tests                           | Yes; No                                                                                           | Yes              | <br>        | Yes              | <br>  | Required |
| T04.INT  | Integration tests                    | Yes; No                                                                                           | Yes              | <br>        | Yes              | <br>  | Required |
| T04.ARCH | Architecture (dependency rule) tests | Yes; No                                                                                           | No               | <br>        | No               | <br>  | Required |
| T04.E2E  | End-to-end smoke tests               | Yes; No                                                                                           | No               | <br>        | No               | <br>  | Required |
| T05      | Unit test coverage                   | Coverage report; Coverage report + minimum threshold; None                                        | Coverage report  | <br>        | Coverage report  | <br>  | Required |
| T06      | Code formatter                       | dotnet format; Spotless / google-java-format; ktlint; Prettier; Ruff / Black; gofmt; Other        | dotnet format    | <br>        | dotnet format    | <br>  | Required |
| T07      | Lint / static analysis               | Roslyn analyzers; Checkstyle / SpotBugs; detekt; ESLint; Ruff / Pylint; golangci-lint; Other      | Roslyn analyzers | <br>        | Roslyn analyzers | <br>  | Required |

## 10. Development & Delivery

| ID    | Question                      | Options                                                                      | Default                         | Your Answer | Effective Answer | Notes | Priority |
| ----- | ----------------------------- | ---------------------------------------------------------------------------- | ------------------------------- | ----------- | ---------------- | ----- | -------- |
| DEV01 | Local development environment | Docker Compose; .NET Aspire; Dev Containers; Local services (no containers)  | Docker Compose                  | <br>        | Docker Compose   | <br>  | Required |
| DEV02 | Local secrets                 | User secrets + git-ignored .env; Git-ignored .env only; Local secret manager | User secrets + git-ignored .env | <br>        | Same             | <br>  | Required |
| DEV03 | Container image               | Dockerfile (multi-stage); Buildpacks / Jib; None                             | Dockerfile (multi-stage)        | <br>        | Same             | <br>  | Required |

## 11. Security

| ID    | Question                    | Options                                                                                            | Default             | Your Answer | Effective Answer    | Notes | Priority |
| ----- | --------------------------- | -------------------------------------------------------------------------------------------------- | ------------------- | ----------- | ------------------- | ----- | -------- |
| SEC02 | Data sensitivity            | Public; Internal; Personal data; Financial / regulated; Need assessment                            | <br>                | <br>        | <br>                | <br>  | Required |
| SEC03 | Secret store when deployed  | AWS Secrets Manager; Azure Key Vault; HashiCorp Vault; Platform environment variables; Not decided | AWS Secrets Manager | <br>        | AWS Secrets Manager | <br>  | Required |
| SEC04 | Audit trail of user actions | Yes; No                                                                                            | No                  | <br>        | No                  | <br>  | Optional |

---

## Notes

- `Default`: Baseline configuration.
- `Your Answer`: User-provided configuration.
- `Effective Answer`: Final value used when scaffolding the project.
- `Notes`: Additional implementation details or custom requirements.
- `Priority`: Whether the question must be answered or is optional.
- Blank values indicate that no value has been specified yet.
