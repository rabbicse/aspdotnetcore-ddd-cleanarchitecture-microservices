# syntax=docker/dockerfile:1
# Message sandbox: one static Go binary, one image.
#   docker build -t message-sandbox:local tools/message-sandbox

FROM golang:1.27 AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN --mount=type=cache,target=/go/pkg/mod go mod download
COPY . .
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/message-sandbox ./cmd/message-sandbox

# Distroless: no shell, runs as a non-root user. The health check calls "<binary> healthcheck" (probes /healthz).
# 8080: inbox page and JSON API. 1025: SMTP.
FROM gcr.io/distroless/static-debian12:nonroot AS sandbox
COPY --from=build /out/message-sandbox /message-sandbox
EXPOSE 8080 1025
HEALTHCHECK --interval=10s --timeout=4s --start-period=5s --retries=5 CMD ["/message-sandbox", "healthcheck"]
ENTRYPOINT ["/message-sandbox"]
