# CLAUDE.md: Audit

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

`microservices/Audit` is the audit trail, written in **Go** (its own `go.mod`, README and
`audit-ci.yml`): it consumes every integration event's envelope (never the payload) into ClickHouse database `audit`;
run `go test ./...` and `go test -tags integration ./internal/...` from there.
With the `ha` overlay ClickHouse is two replicas with Keeper: the init script makes the databases `Replicated`, the
store picks `Replicated*MergeTree` from the database engine (keep new tables on `ENGINE = ...MergeTree` so the
rewrite applies), `*_CLICKHOUSE_ADDR` lists both replicas, and inserts carry a deduplication token; integration tests
run on a plain and a `Replicated` server (README, "Replicated").
