# CLAUDE.md: Audit

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Audit` is the audit trail, written in **Go** (its own `go.mod`, README and
`audit-ci.yml`): it consumes every integration event's envelope (never the payload) into ClickHouse database `audit`;
run `go test ./...` and `go test -tags integration ./internal/...` from there.
