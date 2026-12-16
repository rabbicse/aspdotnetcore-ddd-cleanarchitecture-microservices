// Package domain holds the sandbox's one concept: a message that was "delivered" to it, by email or SMS.
// It knows nothing about SMTP, HTTP or storage.
package domain

import (
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"strings"
	"time"
)

// Channel is how a message arrived.
type Channel string

// The channels the sandbox accepts.
const (
	ChannelEmail Channel = "email"
	ChannelSMS   Channel = "sms"
)

// ParseChannel accepts "email" or "sms" (any case). An empty string means "any channel" and returns "", nil.
func ParseChannel(s string) (Channel, error) {
	switch c := Channel(strings.ToLower(strings.TrimSpace(s))); c {
	case "", ChannelEmail, ChannelSMS:
		return c, nil
	default:
		return "", fmt.Errorf("%w: unknown channel %q (use email or sms)", ErrInvalid, s)
	}
}

// Limits keep one message from filling the store.
const (
	MaxSMSTextLength = 1600 // ten concatenated SMS segments
	MaxRecipients    = 100
	MaxAddressLength = 320
)

// ErrInvalid is wrapped by every validation error.
var ErrInvalid = errors.New("invalid message")

// ErrNotFound is returned when a message does not exist.
var ErrNotFound = errors.New("message not found")

// Message is one email or SMS the sandbox received. It is immutable once created.
type Message struct {
	ID         string
	Channel    Channel
	From       string
	To         []string
	Subject    string
	Text       string
	HTML       string
	ReceivedOn time.Time
}

// NewEmail validates and builds an email message.
func NewEmail(id, from string, to []string, subject, text, html string, receivedOn time.Time) (Message, error) {
	recipients, err := cleanRecipients(to)
	if err != nil {
		return Message{}, err
	}
	if len(from) > MaxAddressLength {
		return Message{}, fmt.Errorf("%w: sender is too long", ErrInvalid)
	}
	return Message{
		ID:         id,
		Channel:    ChannelEmail,
		From:       strings.TrimSpace(from),
		To:         recipients,
		Subject:    subject,
		Text:       text,
		HTML:       html,
		ReceivedOn: receivedOn.UTC(),
	}, nil
}

// NewSMS validates and builds an SMS. The recipient is kept as given (a phone number or any opaque address).
func NewSMS(id, from, to, text string, receivedOn time.Time) (Message, error) {
	to = strings.TrimSpace(to)
	if to == "" {
		return Message{}, fmt.Errorf("%w: to is required", ErrInvalid)
	}
	if len(to) > MaxAddressLength || len(from) > MaxAddressLength {
		return Message{}, fmt.Errorf("%w: address is too long", ErrInvalid)
	}
	if strings.TrimSpace(text) == "" {
		return Message{}, fmt.Errorf("%w: text is required", ErrInvalid)
	}
	if len([]rune(text)) > MaxSMSTextLength {
		return Message{}, fmt.Errorf("%w: text is longer than %d characters", ErrInvalid, MaxSMSTextLength)
	}
	return Message{
		ID:         id,
		Channel:    ChannelSMS,
		From:       strings.TrimSpace(from),
		To:         []string{to},
		Text:       text,
		ReceivedOn: receivedOn.UTC(),
	}, nil
}

// SentTo reports whether address is one of the recipients (case-insensitive).
func (m Message) SentTo(address string) bool {
	for _, r := range m.To {
		if strings.EqualFold(r, address) {
			return true
		}
	}
	return false
}

// Filter selects messages. Zero values match everything.
type Filter struct {
	To      string
	Channel Channel
	Limit   int
}

// Paging limits for queries.
const (
	DefaultLimit = 50
	MaxLimit     = 500
)

// Normalize trims the filter and clamps the limit to [1, MaxLimit] (0 = DefaultLimit).
func (f Filter) Normalize() Filter {
	f.To = strings.TrimSpace(f.To)
	switch {
	case f.Limit <= 0:
		f.Limit = DefaultLimit
	case f.Limit > MaxLimit:
		f.Limit = MaxLimit
	}
	return f
}

// Matches reports whether m passes the filter (the limit is applied by the store).
func (f Filter) Matches(m Message) bool {
	if f.Channel != "" && m.Channel != f.Channel {
		return false
	}
	if f.To != "" && !m.SentTo(f.To) {
		return false
	}
	return true
}

// NewID returns a random 128-bit id as 32 hex characters.
func NewID() string {
	var b [16]byte
	_, _ = rand.Read(b[:]) // crypto/rand never fails on supported platforms
	return hex.EncodeToString(b[:])
}

func cleanRecipients(to []string) ([]string, error) {
	out := make([]string, 0, len(to))
	for _, r := range to {
		if r = strings.TrimSpace(r); r != "" {
			if len(r) > MaxAddressLength {
				return nil, fmt.Errorf("%w: recipient is too long", ErrInvalid)
			}
			out = append(out, r)
		}
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("%w: at least one recipient is required", ErrInvalid)
	}
	if len(out) > MaxRecipients {
		return nil, fmt.Errorf("%w: more than %d recipients", ErrInvalid, MaxRecipients)
	}
	return out, nil
}
