# 10. CI/CD

Continuous integration runs on GitHub Actions: **14 workflows** in `.github/workflows`, one per deployable unit plus
the cross-service storyline. Each runs only when its own code (or the infrastructure it depends on) changes, on
pushes to `master` and `feature/**` branches, on pull requests, and on demand (`workflow_dispatch`). Each has
`permissions: contents: read` and a per-ref concurrency group that cancels superseded runs.

## 10.1 The workflows

| Workflow | Path filters (besides itself) | What it does |
|---|---|---|
| `kyc-ci.yml` | `microservices/KYC/**`, `devops/**`, `microservices/Audit/**` (also `modernize/**` branches) | Restore, build in Release, fast tests, integration tests, coverage artefact; then a second job: start `postgres search analytics audit loadtest`, KYC E2E, the Audit Go E2E, a k6 smoke test |
| `wallet-ci.yml` | `microservices/Wallet/**` | Build, fast tests, integration tests (Testcontainers PostgreSQL), build both images |
| `screening-ci.yml` | `microservices/Screening/**`, `devops/compose/compose.screening.yml`, `devops/debezium/**` | Build, fast tests, integration tests (PostgreSQL, Elasticsearch), images |
| `payout-ci.yml` | `microservices/Payout/**` | Build, fast tests, integration tests, images |
| `partners-ci.yml` | `microservices/Partners/**`, `devops/**`, `docs/events.md` | Build, fast tests, integration tests (PostgreSQL), image |
| `notification-ci.yml` | `microservices/Notification/**` | Build, fast tests, integration tests (PostgreSQL, Mailpit, Kafka), image |
| `accounting-ci.yml` | `microservices/Accounting/**`, `docs/events.md` | Build, fast tests, integration tests, images |
| `gateway-ci.yml` | `microservices/Gateway/**`, `devops/compose/compose.gateway*.yml` | Build, in-process tests, image, a smoke run of the image |
| `audit-ci.yml` | `microservices/Audit/**`, `devops/clickhouse/**` | `gofmt`, `go vet`, unit tests with `-race`, integration tests, images |
| `analytics-ci.yml` | `microservices/Analytics/**`, `devops/clickhouse/**` | `gofmt`, `go vet`, unit tests with `-race`, integration tests, `consumer` and `api` images |
| `realtime-ci.yml` | `microservices/Realtime/**` | `gofmt`, `go vet`, unit tests with `-race`, integration tests, image |
| `message-sandbox-ci.yml` | `tools/message-sandbox/**` | `gofmt`, `go vet`, unit tests with `-race`, integration tests, image |
| `web-ci.yml` | `clients/web/**`, `devops/compose/compose.web.yml` | `npm ci`, lint, typecheck, Vitest, production build, image |
| `mobile-ci.yml` | `clients/mobile/**` | Flutter 3.44.0 on Linux: format check, analyze, tests, Android debug APK; the unsigned iOS build on `macos-latest` runs **only on manual dispatch** |
| `storyline-e2e.yml` | `microservices/**`, `tools/message-sandbox/**`, `devops/**`, `tests/Storyline.EndToEndTests/**` (pushes to `master` only, and on demand) | Start `postgres search wallet screening payout partners notification accounting`, run the six-case storyline, upload `compose ps` and every container's log on failure |
| `web-e2e.yml` | `clients/web/**`, `microservices/**`, `tools/message-sandbox/**`, `devops/**` (pushes to `master` only, and on demand) | Start the storyline stack plus `web realtime gateway`, install Chromium, run the Playwright suite (`clients/web/e2e`); on failure upload the HTML report, traces and compose logs |

Shared pieces:

- `.github/scripts/report-failures.py` turns failed tests (TRX results) and restore/build logs into GitHub annotations.
- Test results (TRX) and, for stack jobs, the container logs are uploaded as artefacts on every run.
- Stack jobs validate the compose configuration first (`up.sh <overlays> -- config --quiet`), start with
  `up --build --detach --wait --wait-timeout 600` (900 for the storyline) from a copied `devops/.env.example` (the
  `CHANGE_ME` placeholders are valid values for CI), and always tear down with `down --volumes`.
- `.github/dependabot.yml` checks weekly for updates of KYC's NuGet packages and Docker base images and of the GitHub
  Actions used by every workflow, grouping Microsoft and testing packages and refusing major upgrades of
  runtime-versioned packages (the services target .NET 10 LTS). The other services' packages are not covered yet.

## 10.2 Badges and status

The root README shows a badge per workflow. A red storyline run on `master` means a cross-service contract broke even
though every service's own CI may be green; the uploaded `compose.log` is the first place to look.

## 10.3 Working with the workflows

- Workflow files must be pushed over SSH: the `gh` token used for the repository lacks the `workflow` scope.
- A new service gets its own `<service>-ci.yml`, modelled on `kyc-ci.yml`, with path filters for its folder,
  `devops/**` where it runs in the stack, `docs/events.md` where it consumes events, and the workflow file itself
  (chapter 12).
- Mehedi.* packages are released from their own repositories by tag; a service picks a new version by bumping its
  `Directory.Packages.props`.

## 10.4 Delivery

Every service ships as a Docker image built from its own multi-stage Dockerfile (non-root; distroless for the Go
services), with one target per host (`api` and `worker` for the .NET services; `consumer` and `api` for Audit and
Analytics). There is no deployment pipeline in the repository: the Compose stack in `devops/` is the reference
deployment for development and CI, with health checks, one-shot init containers and `127.0.0.1`-bound ports. In
production, migrations should run as a deployment step (`Database:MigrateOnStartup` is `true` only in `Docker`, and for KYC also in `Development`), and
secrets should come from the platform's secret store.
