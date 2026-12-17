package app

import (
	"context"
	"errors"
	"math/rand/v2"
	"time"
)

// ErrChaosRefused is returned when the chaos policy decides to refuse a message.
var ErrChaosRefused = errors.New("refused by the sandbox's chaos settings")

// Chaos makes SMTP delivery slow or unreliable on purpose, so a sender's retries can be seen working.
// The zero value does nothing.
type Chaos struct {
	// Delay is waited before every message is accepted or refused.
	Delay time.Duration
	// FailureRate is the share of messages refused with a transient error, 0 to 1.
	FailureRate float64
	// Rand returns a number in [0, 1). Nil uses math/rand/v2.
	Rand func() float64
}

// Enabled reports whether the policy changes anything.
func (c Chaos) Enabled() bool { return c.Delay > 0 || c.FailureRate > 0 }

// Apply waits Delay (or until ctx ends), then returns ErrChaosRefused for FailureRate of the calls.
func (c Chaos) Apply(ctx context.Context) error {
	if c.Delay > 0 {
		timer := time.NewTimer(c.Delay)
		defer timer.Stop()
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-timer.C:
		}
	}
	if c.FailureRate <= 0 {
		return nil
	}
	r := c.Rand
	if r == nil {
		r = rand.Float64
	}
	if r() < c.FailureRate {
		return ErrChaosRefused
	}
	return nil
}
