package push_test

import (
	"errors"
	"testing"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Realtime/internal/push"
)

func TestPublishReachesSubscribersOnceEach(t *testing.T) {
	hub := push.NewHub(push.Limits{SendBuffer: 4})
	owner, _ := hub.Register("sub:a", []string{push.OwnerKey("a")})
	operator, _ := hub.Register("sub:op", []string{push.KeyAll})
	other, _ := hub.Register("sub:b", []string{push.OwnerKey("b")})

	delivered, dropped := hub.Publish(push.Notification{Type: "wallet.opened"},
		[]string{push.KeyAll, push.OwnerKey("a"), push.OwnerKey("a"), push.CustomerKey(customer)})
	if delivered != 2 || dropped != 0 {
		t.Fatalf("delivered %d dropped %d", delivered, dropped)
	}
	if len(owner.Send()) != 1 || len(operator.Send()) != 1 || len(other.Send()) != 0 {
		t.Fatalf("queues: %d %d %d", len(owner.Send()), len(operator.Send()), len(other.Send()))
	}
}

func TestASlowClientIsDropped(t *testing.T) {
	hub := push.NewHub(push.Limits{SendBuffer: 2})
	slow, _ := hub.Register("sub:a", []string{push.OwnerKey("a")})
	for range 2 {
		hub.Publish(push.Notification{}, []string{push.OwnerKey("a")})
	}
	if _, dropped := hub.Publish(push.Notification{}, []string{push.OwnerKey("a")}); dropped != 1 {
		t.Fatalf("dropped = %d", dropped)
	}
	select {
	case <-slow.Done():
	default:
		t.Fatal("slow client not dropped")
	}
	if code, reason := slow.Reason(); code != push.CloseTryAgainLater || reason != "slow consumer" {
		t.Fatalf("reason %d %q", code, reason)
	}
}

func TestLimits(t *testing.T) {
	hub := push.NewHub(push.Limits{MaxConnections: 3, MaxConnectionsPerOwner: 2})
	a1, _ := hub.Register("sub:a", []string{"k"})
	if _, err := hub.Register("sub:a", []string{"k"}); err != nil {
		t.Fatal(err)
	}
	if _, err := hub.Register("sub:a", []string{"k"}); !errors.Is(err, push.ErrTooManyForOwner) {
		t.Fatalf("per owner: %v", err)
	}
	// Auth off: no principal, no per-user limit, only the total.
	if _, err := hub.Register("", []string{"k"}); err != nil {
		t.Fatal(err)
	}
	if _, err := hub.Register("", []string{"k"}); !errors.Is(err, push.ErrTooManyConnections) {
		t.Fatalf("total: %v", err)
	}
	hub.Unregister(a1)
	hub.Unregister(a1)
	if hub.Connections() != 2 {
		t.Fatalf("connections = %d", hub.Connections())
	}
	if _, err := hub.Register("sub:a", []string{"k"}); err != nil {
		t.Fatalf("after unregister: %v", err)
	}
}

func TestShutdownDropsEveryone(t *testing.T) {
	hub := push.NewHub(push.Limits{})
	c, _ := hub.Register("", []string{push.KeyAll})
	hub.Shutdown()
	<-c.Done()
	if code, _ := c.Reason(); code != push.CloseGoingAway {
		t.Fatalf("code = %d", code)
	}
}
