# syntax=docker/dockerfile:1
# Realtime: one static Go binary.
#   docker build -t realtime:local microservices/Realtime

FROM golang:1.27 AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN --mount=type=cache,target=/go/pkg/mod go mod download
COPY . .
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/realtime ./cmd/realtime

# Distroless: no shell, runs as a non-root user. The health check calls "realtime healthcheck".
FROM gcr.io/distroless/static-debian12:nonroot
COPY --from=build /out/realtime /realtime
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=4s --start-period=20s --retries=5 CMD ["/realtime", "healthcheck"]
ENTRYPOINT ["/realtime"]
