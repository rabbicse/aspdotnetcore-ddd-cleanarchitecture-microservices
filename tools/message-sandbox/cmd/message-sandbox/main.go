// Command message-sandbox is a fake email and SMS provider for local and test environments: it accepts every email
// over SMTP and every SMS over HTTP, keeps them, and shows them in a small inbox page and a JSON API.
//
//	message-sandbox              run
//	message-sandbox healthcheck  probe /healthz and exit 0 or 1 (the container's health check)
package main

import (
	"context"
	"log/slog"
	"net"
	"os"
	"os/signal"
	"syscall"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/config"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/platform"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/sandbox"
)

func main() {
	httpAddr := os.Getenv("SANDBOX_HTTP_ADDR")
	if httpAddr == "" {
		httpAddr = config.DefaultHTTPAddr
	}
	platform.RunHealthcheckIfAsked(httpAddr)

	log := platform.Logger()
	if err := run(log); err != nil {
		log.Error("message-sandbox stopped", "error", err)
		os.Exit(1)
	}
}

func run(log *slog.Logger) error {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	cfg, err := config.Load(os.Getenv)
	if err != nil {
		return err
	}

	httpListener, err := net.Listen("tcp", cfg.HTTPAddr)
	if err != nil {
		return err
	}
	smtpListener, err := net.Listen("tcp", cfg.SMTPAddr)
	if err != nil {
		_ = httpListener.Close()
		return err
	}
	return sandbox.Run(ctx, cfg, log, httpListener, smtpListener)
}
