// Package platform holds process plumbing: logging, startup retries, HTTP serving and the container health check.
package platform

import (
	"context"
	"errors"
	"log/slog"
	"net/http"
	"os"
	"time"
)

// Logger writes JSON logs to stdout. REALTIME_LOG_LEVEL=debug turns on debug logs.
func Logger(service string) *slog.Logger {
	level := slog.LevelInfo
	if os.Getenv("REALTIME_LOG_LEVEL") == "debug" {
		level = slog.LevelDebug
	}
	return slog.New(slog.NewJSONHandler(os.Stdout, &slog.HandlerOptions{Level: level})).With("service", service)
}

// Retry calls fn until it succeeds or ctx ends, waiting between attempts (1s doubling, at most 15s). Dependencies
// started by compose may still be warming up when the process starts.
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

// Serve runs an HTTP server until ctx ends, then shuts it down gracefully.
// beforeShutdown runs first (it closes the WebSocket connections, which Shutdown does not track).
func Serve(ctx context.Context, log *slog.Logger, addr string, handler http.Handler, beforeShutdown func()) error {
	server := &http.Server{
		Addr:              addr,
		Handler:           handler,
		ReadHeaderTimeout: 5 * time.Second,
		// No ReadTimeout/WriteTimeout: they would cut long-lived WebSocket connections. The WebSocket handler sets
		// its own write timeout per message and pings idle connections.
		IdleTimeout: 60 * time.Second,
	}

	errs := make(chan error, 1)
	go func() {
		log.Info("http listening", "addr", addr)
		errs <- server.ListenAndServe()
	}()

	select {
	case err := <-errs:
		return err
	case <-ctx.Done():
	}

	if beforeShutdown != nil {
		beforeShutdown()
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

// RunHealthcheckIfAsked handles "<binary> healthcheck": it probes /health/ready on addr (the server's listen address,
// such as ":8080") and exits 0 or 1. The runtime image is distroless, with no shell or curl, so the container health
// check calls the binary itself.
func RunHealthcheckIfAsked(addr string) {
	if len(os.Args) < 2 || os.Args[1] != "healthcheck" {
		return
	}

	host := addr
	if len(host) > 0 && host[0] == ':' {
		host = "127.0.0.1" + host
	}

	client := &http.Client{Timeout: 3 * time.Second}
	resp, err := client.Get("http://" + host + "/health/ready")
	if err != nil {
		os.Exit(1)
	}
	_ = resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		os.Exit(1)
	}
	os.Exit(0)
}
