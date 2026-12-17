package push

import (
	"encoding/json"
	"errors"
	"sync"
)

// Limits bound what one process holds.
type Limits struct {
	MaxConnections         int // all connections
	MaxConnectionsPerOwner int // per principal (the token's subject); not applied to an empty principal (auth off)
	SendBuffer             int // queued notifications per connection; a client that falls further behind is dropped
}

// Errors from Register.
var (
	ErrTooManyConnections = errors.New("too many connections")
	ErrTooManyForOwner    = errors.New("too many connections for this user")
)

// Client is one registered connection. The connection's writer reads Send until Done is closed.
type Client struct {
	principal string
	keys      []string
	send      chan []byte
	done      chan struct{}
	once      sync.Once
	code      int
	reason    string
}

// Send carries the encoded notifications for this connection.
func (c *Client) Send() <-chan []byte { return c.send }

// Done is closed when the hub drops the client (it fell behind).
func (c *Client) Done() <-chan struct{} { return c.done }

// Reason says why the hub dropped the client, as a WebSocket close code and text. Read it after Done is closed.
func (c *Client) Reason() (code int, text string) { return c.code, c.reason }

// WebSocket close codes the hub asks for (RFC 6455).
const (
	CloseGoingAway     = 1001 // the server is shutting down
	CloseTryAgainLater = 1013 // the client fell behind
)

func (c *Client) drop(code int, reason string) {
	c.once.Do(func() {
		c.code, c.reason = code, reason
		close(c.done)
	})
}

// Hub fans notifications out to clients by subscription key. Publishing never blocks: a client whose buffer is full
// is dropped (its connection is closed; it reconnects and re-reads its state).
type Hub struct {
	limits Limits

	mu          sync.RWMutex
	byKey       map[string]map[*Client]struct{}
	clients     map[*Client]struct{}
	byPrincipal map[string]int
}

// NewHub returns an empty hub.
func NewHub(limits Limits) *Hub {
	if limits.SendBuffer <= 0 {
		limits.SendBuffer = 16
	}
	return &Hub{limits: limits, byKey: map[string]map[*Client]struct{}{},
		clients: map[*Client]struct{}{}, byPrincipal: map[string]int{}}
}

// Register adds a client subscribed to keys, or refuses it when a limit is reached.
func (h *Hub) Register(principal string, keys []string) (*Client, error) {
	h.mu.Lock()
	defer h.mu.Unlock()
	if h.limits.MaxConnections > 0 && len(h.clients) >= h.limits.MaxConnections {
		return nil, ErrTooManyConnections
	}
	if principal != "" && h.limits.MaxConnectionsPerOwner > 0 && h.byPrincipal[principal] >= h.limits.MaxConnectionsPerOwner {
		return nil, ErrTooManyForOwner
	}

	c := &Client{principal: principal, keys: keys, send: make(chan []byte, h.limits.SendBuffer), done: make(chan struct{})}
	for _, k := range keys {
		set := h.byKey[k]
		if set == nil {
			set = map[*Client]struct{}{}
			h.byKey[k] = set
		}
		set[c] = struct{}{}
	}
	h.clients[c] = struct{}{}
	h.byPrincipal[principal]++
	return c, nil
}

// Unregister removes a client. Calling it twice is harmless.
func (h *Hub) Unregister(c *Client) {
	h.mu.Lock()
	defer h.mu.Unlock()
	if _, ok := h.clients[c]; !ok {
		return
	}
	delete(h.clients, c)
	for _, k := range c.keys {
		if set, ok := h.byKey[k]; ok {
			delete(set, c)
			if len(set) == 0 {
				delete(h.byKey, k)
			}
		}
	}
	if h.byPrincipal[c.principal]--; h.byPrincipal[c.principal] <= 0 {
		delete(h.byPrincipal, c.principal)
	}
	c.drop(CloseGoingAway, "closed")
}

// Connections is the number of registered clients.
func (h *Hub) Connections() int {
	h.mu.RLock()
	defer h.mu.RUnlock()
	return len(h.clients)
}

// Publish sends n to every client subscribed to any of keys, once per client. It returns how many clients got it
// and how many were dropped because they had fallen behind.
func (h *Hub) Publish(n Notification, keys []string) (delivered, dropped int) {
	body, err := json.Marshal(n)
	if err != nil {
		return 0, 0 // cannot happen: the notification is strings only
	}

	h.mu.RLock()
	defer h.mu.RUnlock()
	seen := map[*Client]struct{}{}
	for _, k := range keys {
		for c := range h.byKey[k] {
			if _, ok := seen[c]; ok {
				continue
			}
			seen[c] = struct{}{}
			select {
			case <-c.done:
			case c.send <- body:
				delivered++
			default:
				c.drop(CloseTryAgainLater, "slow consumer")
				dropped++
			}
		}
	}
	return delivered, dropped
}

// Shutdown drops every client (their connections close with "going away"); call it before the process exits.
func (h *Hub) Shutdown() {
	h.mu.RLock()
	defer h.mu.RUnlock()
	for c := range h.clients {
		c.drop(CloseGoingAway, "server shutting down")
	}
}
