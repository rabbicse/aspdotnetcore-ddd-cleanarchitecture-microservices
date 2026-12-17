# Message sandbox. Run from tools/message-sandbox; Go settings (GOMODCACHE, GOTOOLCHAIN, ...) come from your environment.

IMAGE ?= message-sandbox:local

.PHONY: build test integration vet fmt lint docker run

# The binary, into bin/.
build:
	CGO_ENABLED=0 go build -trimpath -o bin/message-sandbox ./cmd/message-sandbox

# Unit tests: no Docker.
test:
	go test -count=1 ./...

# End-to-end and PostgreSQL store tests: Docker (Testcontainers).
integration:
	go test -count=1 -tags integration ./...

vet:
	go vet -tags integration ./...

fmt:
	gofmt -w .

# gofmt check + go vet.
lint: vet
	@test -z "$$(gofmt -l .)" || { gofmt -l .; exit 1; }

docker:
	docker build -t $(IMAGE) .

# SMTP on :1025, inbox page and API on :8080.
run:
	go run ./cmd/message-sandbox
