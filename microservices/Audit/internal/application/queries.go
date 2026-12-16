package application

import (
	"context"
	"encoding/base64"
	"errors"
	"fmt"
	"strconv"
	"strings"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Audit/internal/domain/audit"
)

// Page sizes for Search.
const (
	DefaultPageSize = 50
	MaxPageSize     = 500
)

// ErrInvalidQuery is wrapped by every validation failure from Search; the API answers 400.
var ErrInvalidQuery = errors.New("invalid query")

// SearchRequest is a query as the API receives it.
type SearchRequest struct {
	SubjectID string
	Source    string
	EventName string
	From      time.Time
	To        time.Time
	Limit     int    // 0 means DefaultPageSize
	Cursor    string // NextCursor of the previous page
}

// Page is one page of entries, newest first. NextCursor is empty on the last page.
type Page struct {
	Items      []audit.Entry
	NextCursor string
}

// Queries reads the audit trail.
type Queries struct {
	store Store
}

// NewQueries returns the read use cases over store.
func NewQueries(store Store) *Queries { return &Queries{store: store} }

// Search returns one page of entries matching req.
func (q *Queries) Search(ctx context.Context, req SearchRequest) (Page, error) {
	limit := req.Limit
	switch {
	case limit == 0:
		limit = DefaultPageSize
	case limit < 0 || limit > MaxPageSize:
		return Page{}, fmt.Errorf("%w: limit must be between 1 and %d", ErrInvalidQuery, MaxPageSize)
	}

	if !req.From.IsZero() && !req.To.IsZero() && !req.From.Before(req.To) {
		return Page{}, fmt.Errorf("%w: from must be before to", ErrInvalidQuery)
	}

	var after *Cursor
	if req.Cursor != "" {
		c, err := DecodeCursor(req.Cursor)
		if err != nil {
			return Page{}, err
		}
		after = &c
	}

	// Ask for one more than the page to know whether another page follows.
	items, err := q.store.Find(ctx, StoreQuery{
		SubjectID: strings.TrimSpace(req.SubjectID),
		Source:    strings.TrimSpace(req.Source),
		EventName: strings.TrimSpace(req.EventName),
		From:      req.From,
		To:        req.To,
		Limit:     limit + 1,
		After:     after,
	})
	if err != nil {
		return Page{}, err
	}

	page := Page{Items: items}
	if len(items) > limit {
		page.Items = items[:limit]
		last := page.Items[limit-1]
		page.NextCursor = EncodeCursor(Cursor{OccurredOn: last.OccurredOn(), EventID: last.EventID()})
	}
	return page, nil
}

// Get returns one entry by event id, or found=false.
func (q *Queries) Get(ctx context.Context, eventID string) (audit.Entry, bool, error) {
	return q.store.Get(ctx, strings.ToLower(strings.TrimSpace(eventID)))
}

// EncodeCursor makes an opaque, URL-safe cursor.
func EncodeCursor(c Cursor) string {
	raw := strconv.FormatInt(c.OccurredOn.UnixMilli(), 10) + "|" + c.EventID
	return base64.RawURLEncoding.EncodeToString([]byte(raw))
}

// DecodeCursor reverses EncodeCursor. Errors wrap ErrInvalidQuery.
func DecodeCursor(s string) (Cursor, error) {
	bad := fmt.Errorf("%w: cursor is not valid", ErrInvalidQuery)

	raw, err := base64.RawURLEncoding.DecodeString(s)
	if err != nil {
		return Cursor{}, bad
	}

	millis, eventID, ok := strings.Cut(string(raw), "|")
	if !ok || eventID == "" {
		return Cursor{}, bad
	}

	ms, err := strconv.ParseInt(millis, 10, 64)
	if err != nil {
		return Cursor{}, bad
	}
	return Cursor{OccurredOn: time.UnixMilli(ms).UTC(), EventID: eventID}, nil
}
