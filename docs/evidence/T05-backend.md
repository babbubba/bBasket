# T05 — Skeleton backend

- Timestamp: 2026-11-30, Europe/Rome.
- Branch/worktree: `codex/t05-backend`, `C:\source\repos\babbubba\bBasket-t05`.
- Base HEAD: `1461ba959d61aed61b3c5f41272f47c350380b86`.
- SDK/runtime: .NET SDK 10.0.404 and ASP.NET runtime 10.0.15 in Docker images pinned to T04 digests; Windows host SDK 10.0.403 was not used for build.
- Scope: minimal modular API skeleton and real HTTP smoke. No production provider, EF Core, Identity store, schema/migration, or business endpoints.

## Delivered

- Root `global.json`, backend-scoped `Directory.Build.props`/`Directory.Packages.props`, matching imports under `tests/`, and lockfiles; `src/backend/bBasket.sln`. Build settings do not flow into M0 spike projects.
- Projects: `bBasket.Api`, `bBasket.Domain`, `bBasket.Infrastructure`, and `tests/bBasket.Api.Tests`.
- Infrastructure DI seam accepts `IConfiguration` and registers a tagged readiness check; T07 can add PostgreSQL health checks and persistence here. API composition has authentication/authorization middleware hooks, with no scheme or credentials configured; T08 owns Identity.
- `/api/v1/health` and `/api/v1/ready` return only a status string. Readiness evaluates tagged checks and maps degraded/unhealthy to 503 without emitting check names or details.
- RFC 9457 ProblemDetails includes stable `code` and `correlationId`; status-code errors do not return stack traces. OpenAPI document `v1` is available at `/openapi/v1.json` only in Development.
- `Backend:ServiceName` is a non-secret, validated option; no provider/identity secret fields or values are present. OpenAPI/security details are not available in Production.
- Root Dockerfile builds with SDK digest `sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d` and runs on ASP.NET digest `sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21`. `.gitignore` and `.dockerignore` exclude build artifacts.
- Frontend handoff: canonical OpenAPI URL `/openapi/v1.json`, document `v1`; auth routes remain T08 scope. T06 was informed to bootstrap from T04 contract snapshot until those routes are implemented.

## Evidence

| Command / check | Exit | Result |
|---|---:|---|
| `docker run --rm --mount type=bind,source=<worktree>,target=/work --workdir /work <SDK digest> dotnet test src/backend/bBasket.sln -p:RestoreLockedMode=true` | 0 | Restore/build succeeded; 5 passed, 0 failed |
| `docker build --file Dockerfile --tag bbasket-api:t05 .` | 0 | Locked restore and Release publish succeeded using pinned SDK/runtime images |
| Host `dotnet --version` from repository root | 1 | global pin 10.0.404 is intentional; host exposes 10.0.403, so build/test use the pinned Docker SDK |
| Real HTTP requests to containerized Production image: `GET /api/v1/health`, `/api/v1/ready` | 0 | Both 200; each response has only `status` (`ok` / `ready`) |
| Real HTTP `GET /openapi/v1.json` against Production image | 0 | 404 ProblemDetails, code `not_found`, correlation ID present, no stack text |
| Real HTTP `Invoke-WebRequest` for `/api/v1/health`, `/api/v1/ready`, `/api/v1/does-not-exist`, `/openapi/v1.json` in Development SDK container | 0 | 200/200/404/200; ProblemDetails fields verified; OpenAPI 3.1.1 with health/readiness paths |
| `git diff --check` | 0 | No whitespace errors |

An intermediate `dotnet test --no-restore` invocation in a fresh ephemeral SDK container failed because NuGet cache is container-local. Re-running restore+test in one pinned container with `RestoreLockedMode=true` passed. No product test was omitted. No live Identity, Sparky, database, TLS, hardware, or provider call was attempted; these are outside T05.

## Limits / follow-up

- T07 owns EF/Npgsql, persistence services, database readiness registration, initial migration and schema design.
- T08 owns Identity stores, cookie/bearer schemes, CSRF, authorization and persistent protected Data Protection keys. The current skeleton does not persist Data Protection keys; the container emitted the framework’s ephemeral key-storage warning during its run. No authentication endpoint or secret is configured yet.
- T11 owns Compose/CI integration. This Dockerfile is a buildable single API image, not deployment configuration.
- This evidence does not pass G1 or any higher gate; coordinator review and gate handling remain required.
