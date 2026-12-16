# syntax=docker/dockerfile:1
# Audit trail: two static Go binaries, one image per target.
#   docker build --target consumer -t audit-consumer:local microservices/Audit
#   docker build --target api      -t audit-api:local      microservices/Audit

FROM golang:1.27 AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN --mount=type=cache,target=/go/pkg/mod go mod download
COPY . .
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/audit-consumer ./cmd/audit-consumer && \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/audit-api ./cmd/audit-api

# Distroless: no shell, runs as a non-root user. Health checks call "<binary> healthcheck".
FROM gcr.io/distroless/static-debian12:nonroot AS consumer
COPY --from=build /out/audit-consumer /audit-consumer
EXPOSE 8081
HEALTHCHECK --interval=10s --timeout=4s --start-period=20s --retries=5 CMD ["/audit-consumer", "healthcheck"]
ENTRYPOINT ["/audit-consumer"]

FROM gcr.io/distroless/static-debian12:nonroot AS api
COPY --from=build /out/audit-api /audit-api
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=4s --start-period=10s --retries=5 CMD ["/audit-api", "healthcheck"]
ENTRYPOINT ["/audit-api"]
