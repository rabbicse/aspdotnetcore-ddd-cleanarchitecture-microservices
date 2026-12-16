//go:build e2e

// Package e2e drives the running compose stack from outside: a customer registered and verified through the KYC API
// must show up in the audit trail, without personal data.
//
//	KYC_E2E_BASE_URL=http://localhost:8080 AUDIT_E2E_BASE_URL=http://localhost:8090 go test -tags e2e ./test/e2e
//
// The test skips itself when either variable is unset.
package e2e

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"strings"
	"testing"
	"time"
)

type entry struct {
	EventID    string    `json:"eventId"`
	EventName  string    `json:"eventName"`
	Source     string    `json:"source"`
	SubjectID  string    `json:"subjectId"`
	OccurredOn time.Time `json:"occurredOn"`
	Topic      string    `json:"topic"`
}

type page struct {
	Items      []entry `json:"items"`
	NextCursor string  `json:"nextCursor"`
}

var client = &http.Client{Timeout: 10 * time.Second}

func urls(t *testing.T) (kyc, audit string) {
	kyc, audit = os.Getenv("KYC_E2E_BASE_URL"), os.Getenv("AUDIT_E2E_BASE_URL")
	if kyc == "" || audit == "" {
		t.Skip("set KYC_E2E_BASE_URL and AUDIT_E2E_BASE_URL to run against a running stack")
	}
	return strings.TrimRight(kyc, "/"), strings.TrimRight(audit, "/")
}

func TestARegisteredAndVerifiedCustomerIsAudited(t *testing.T) {
	kyc, audit := urls(t)
	lastName := fmt.Sprintf("Audit-%d", time.Now().UnixNano())

	id := register(t, kyc, lastName)
	post(t, kyc+"/api/customers/"+id+"/verify", nil, http.StatusNoContent)

	entries := eventually(t, 60*time.Second, func() ([]entry, bool) {
		p := search(t, audit, url.Values{"subjectId": {id}})
		return p.Items, len(p.Items) >= 2
	})

	names := map[string]bool{}
	for _, e := range entries {
		names[e.EventName] = true
		if e.Source != "kyc" || e.Topic != "kyc.customers" || e.SubjectID != id {
			t.Errorf("entry = %+v", e)
		}
	}
	if !names["kyc.customer-created.v1"] || !names["kyc.customer-verified.v1"] {
		t.Errorf("event names = %v, want created and verified", names)
	}
	if len(entries) != 2 {
		t.Errorf("entries = %d, want exactly 2 (one per event, no duplicates)", len(entries))
	}
	// Newest first.
	if entries[0].OccurredOn.Before(entries[1].OccurredOn) {
		t.Errorf("not newest first: %v then %v", entries[0].OccurredOn, entries[1].OccurredOn)
	}

	// No personal data anywhere in the API's answer, though customer-created carries the name on the bus.
	body := getBody(t, audit+"/api/audit?subjectId="+id, http.StatusOK)
	if strings.Contains(body, lastName) {
		t.Errorf("audit API returned personal data: %s", body)
	}

	one := getBody(t, audit+"/api/audit/"+entries[0].EventID, http.StatusOK)
	if !strings.Contains(one, entries[0].EventID) {
		t.Errorf("GET by id = %s", one)
	}
}

func TestTheAuditAPIValidatesInput(t *testing.T) {
	_, audit := urls(t)
	getBody(t, audit+"/api/audit?limit=100000", http.StatusBadRequest)
	getBody(t, audit+"/api/audit/00000000-0000-4000-8000-000000000000", http.StatusNotFound)
}

func register(t *testing.T, kyc, lastName string) string {
	t.Helper()
	body := map[string]any{
		"firstName": "Ada", "lastName": lastName, "dob": "1990-05-17",
		"customerAddress": map[string]string{"city": "London", "country": "United Kingdom"},
	}
	resp := post(t, kyc+"/api/customers", body, http.StatusCreated)

	var created struct {
		ID string `json:"id"`
	}
	if err := json.Unmarshal(resp, &created); err != nil || created.ID == "" {
		t.Fatalf("create response %s: %v", resp, err)
	}
	return created.ID
}

func search(t *testing.T, audit string, q url.Values) page {
	t.Helper()
	var p page
	if err := json.Unmarshal([]byte(getBody(t, audit+"/api/audit?"+q.Encode(), http.StatusOK)), &p); err != nil {
		t.Fatal(err)
	}
	return p
}

func post(t *testing.T, target string, body any, want int) []byte {
	t.Helper()
	var reader io.Reader = http.NoBody
	if body != nil {
		b, _ := json.Marshal(body)
		reader = bytes.NewReader(b)
	}

	resp, err := client.Post(target, "application/json", reader)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	out, _ := io.ReadAll(resp.Body)
	if resp.StatusCode != want {
		t.Fatalf("POST %s = %d, want %d: %s", target, resp.StatusCode, want, out)
	}
	return out
}

func getBody(t *testing.T, target string, want int) string {
	t.Helper()
	resp, err := client.Get(target)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	out, _ := io.ReadAll(resp.Body)
	if resp.StatusCode != want {
		t.Fatalf("GET %s = %d, want %d: %s", target, resp.StatusCode, want, out)
	}
	return string(out)
}

func eventually[T any](t *testing.T, timeout time.Duration, probe func() (T, bool)) T {
	t.Helper()
	deadline := time.Now().Add(timeout)
	for {
		v, ok := probe()
		if ok {
			return v
		}
		if time.Now().After(deadline) {
			t.Fatalf("condition not met within %s (last value %v)", timeout, v)
		}
		time.Sleep(time.Second)
	}
}
