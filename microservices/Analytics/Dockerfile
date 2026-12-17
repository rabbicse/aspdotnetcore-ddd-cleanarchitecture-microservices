# syntax=docker/dockerfile:1
# Analytics: two static Go binaries, one image per target.
#   docker build --target consumer -t analytics-consumer:local microservices/Analytics
#   docker build --target api      -t analytics-api:local      microservices/Analytics

FROM golang:1.27 AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN --mount=type=cache,target=/go/pkg/mod go mod download
COPY . .
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/analytics-consumer ./cmd/analytics-consumer && \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/analytics-api ./cmd/analytics-api

# Distroless: no shell, runs as a non-root user. Health checks call "<binary> healthcheck".
FROM gcr.io/distroless/static-debian12:nonroot AS consumer
COPY --from=build /out/analytics-consumer /analytics-consumer
EXPOSE 8081
HEALTHCHECK --interval=10s --timeout=4s --start-period=20s --retries=5 CMD ["/analytics-consumer", "healthcheck"]
ENTRYPOINT ["/analytics-consumer"]

FROM gcr.io/distroless/static-debian12:nonroot AS api
COPY --from=build /out/analytics-api /analytics-api
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=4s --start-period=10s --retries=5 CMD ["/analytics-api", "healthcheck"]
ENTRYPOINT ["/analytics-api"]
