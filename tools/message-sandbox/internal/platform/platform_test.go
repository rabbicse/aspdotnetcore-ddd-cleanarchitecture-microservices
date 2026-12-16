package platform_test

import (
	"net"
	"net/http"
	"net/http/httptest"
	"testing"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tools/message-sandbox/internal/platform"
)

func TestHealthcheck(t *testing.T) {
	status := http.StatusOK
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/healthz" {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		w.WriteHeader(status)
	}))
	defer server.Close()

	_, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	if code := platform.Healthcheck(":" + port); code != 0 {
		t.Fatalf("healthy server: exit %d", code)
	}

	status = http.StatusServiceUnavailable
	if code := platform.Healthcheck(":" + port); code != 1 {
		t.Fatalf("unhealthy server: exit %d", code)
	}

	if code := platform.Healthcheck("not-an-address"); code != 1 {
		t.Fatalf("bad address: exit %d", code)
	}
}
