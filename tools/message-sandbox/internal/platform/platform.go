// Package platform holds process plumbing: logging, startup retries, HTTP serving and the container health check.
package platform

import (
	"context"
	"errors"
	"log/slog"
	"net"
	"net/http"
	"os"
	"time"
)

// Logger writes JSON logs to stdout. SANDBOX_LOG_LEVEL=debug turns on debug logs (including SMTP protocol errors).
func Logger() *slog.Logger {
	level := slog.LevelInfo
	if os.Getenv("SANDBOX_LOG_LEVEL") == "debug" {
		level = slog.LevelDebug
	}
	return slog.New(slog.NewJSONHandler(os.Stdout, &slog.HandlerOptions{Level: level})).With("service", "message-sandbox")
}

// Retry calls fn until it succeeds or ctx ends, waiting 1s doubling up to 15s between attempts.
func Retry(ctx context.Context, log *slog.Logger, what string, fn func(context.Context) error) error {
	delay := time.Second
	for attempt := 1; ; attempt++ {
		err := fn(ctx)
		if err == nil {
			return nil
		}
		if ctx.Err() != nil {
			return ctx.Err()
		}
		log.Warn(what+" failed; retrying", "attempt", attempt, "retry_in", delay, "error", err)
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-time.After(delay):
		}
		delay = min(delay*2, 15*time.Second)
	}
}

// Serve runs an HTTP server on l until ctx ends, then shuts it down gracefully.
func Serve(ctx context.Context, log *slog.Logger, l net.Listener, handler http.Handler) error {
	server := &http.Server{
		Handler:           handler,
		ReadHeaderTimeout: 5 * time.Second,
		ReadTimeout:       10 * time.Second,
		WriteTimeout:      30 * time.Second,
		IdleTimeout:       60 * time.Second,
	}

	errs := make(chan error, 1)
	go func() {
		log.Info("http listening", "addr", l.Addr().String())
		errs <- server.Serve(l)
	}()

	select {
	case err := <-errs:
		return err
	case <-ctx.Done():
	}

	shutdown, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	if err := server.Shutdown(shutdown); err != nil {
		return err
	}
	if err := <-errs; !errors.Is(err, http.ErrServerClosed) {
		return err
	}
	return nil
}

// RunHealthcheckIfAsked handles "<binary> healthcheck": it probes /healthz on addr (the HTTP listen address, such as
// ":8080") and exits 0 or 1. The image is distroless, with no shell or curl, so the container calls the binary itself.
func RunHealthcheckIfAsked(addr string) {
	if len(os.Args) < 2 || os.Args[1] != "healthcheck" {
		return
	}
	os.Exit(Healthcheck(addr))
}

// Healthcheck probes http://addr/healthz and returns the exit code: 0 when it answers 200, 1 otherwise.
func Healthcheck(addr string) int {
	host, port, err := net.SplitHostPort(addr)
	if err != nil {
		return 1
	}
	if host == "" || host == "0.0.0.0" || host == "::" {
		host = "127.0.0.1"
	}

	client := &http.Client{Timeout: 3 * time.Second}
	resp, err := client.Get("http://" + net.JoinHostPort(host, port) + "/healthz")
	if err != nil {
		return 1
	}
	_ = resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return 1
	}
	return 0
}
