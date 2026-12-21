package application_test

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/application"
	"github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/microservices/Analytics/internal/domain/facts"
)

var now = time.Date(2026, 12, 17, 10, 0, 0, 0, time.UTC)

const (
	customer  = "6b1d5c1e-8a51-4c43-9d34-3a8f0f1b2c3d"
	customer2 = "7c2e6d2f-9b62-4d54-8e45-4b9f1f2c3d4e"
	wallet    = "1a2b3c4d-0000-4000-8000-00000000000a"
	wallet2   = "1a2b3c4d-0000-4000-8000-00000000000b"
	transfer  = "2b3c4d5e-0000-4000-8000-00000000000c"
	withdraw  = "3c4d5e6f-0000-4000-8000-00000000000d"
	payout    = "4d5e6f70-0000-4000-8000-00000000000e"
	screening = "5e6f7081-0000-4000-8000-00000000000f"
	topUp     = "6f708192-0000-4000-8000-000000000010"
)

// fakeStore keeps the batches it was given.
type fakeStore struct {
	batches []facts.Batch
	err     error
}

func (s *fakeStore) Append(_ context.Context, b facts.Batch) error {
	if s.err != nil {
		return s.err
	}
	s.batches = append(s.batches, b)
	return nil
}

func (s *fakeStore) all() facts.Batch {
	var out facts.Batch
	for _, b := range s.batches {
		out.CustomerEvents = append(out.CustomerEvents, b.CustomerEvents...)
		out.WalletOperations = append(out.WalletOperations, b.WalletOperations...)
		out.TransferRequests = append(out.TransferRequests, b.TransferRequests...)
		out.PayoutRequests = append(out.PayoutRequests, b.PayoutRequests...)
		out.PayoutResults = append(out.PayoutResults, b.PayoutResults...)
		out.ScreeningResults = append(out.ScreeningResults, b.ScreeningResults...)
	}
	return out
}

var ids = 0

func message(name, payload string) application.Message {
	ids++
	return application.Message{
		Headers: map[string]string{
			application.HeaderEventID:    fmt.Sprintf("00000000-0000-4000-8000-%012d", ids),
			application.HeaderEventName:  name,
			application.HeaderOccurredOn: "2026-12-17T09:30:00.1234567Z",
		},
		Key:      customer,
		Value:    []byte(payload),
		Position: application.Position{Topic: "t", Offset: int64(ids)},
	}
}

func ingest(t *testing.T, messages ...application.Message) (*fakeStore, application.Result) {
	t.Helper()
	store := &fakeStore{}
	result, err := application.NewIngestor(store, func() time.Time { return now }).Ingest(context.Background(), messages)
	if err != nil {
		t.Fatal(err)
	}
	return store, result
}

func TestEveryContractEventBecomesAFact(t *testing.T) {
	store, result := ingest(t,
		message(application.EventCustomerCreated, `{"customerId":"`+customer+`","firstName":"Ada","lastName":"Lovelace","status":"Pending"}`),
		message(application.EventCustomerUpdated, `{"customerId":"`+customer+`","firstName":"Ada","lastName":"Byron","status":"Pending"}`),
		message(application.EventCustomerVerified, `{"customerId":"`+customer+`","ownerId":"user-123"}`),
		message(application.EventCustomerRejected, `{"customerId":"`+customer2+`"}`),
		message(application.EventCustomerDeleted, `{"customerId":"`+customer2+`"}`),
		message(application.EventCustomerDocumentUploaded, `{"customerId":"`+customer+`","documentId":"`+wallet+`","kind":"Selfie"}`),
		message(application.EventWalletOpened, `{"walletId":"`+wallet+`","customerId":"`+customer+`","currency":"BDT"}`),
		message(application.EventWalletToppedUp, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":150000,"currency":"BDT","balance":150000}`),
		message(application.EventTransferScreeningRequested, `{"transferId":"`+transfer+`","senderWalletId":"`+wallet+`","senderCustomerId":"`+customer+`","recipientWalletId":"`+wallet2+`","recipientCustomerId":"`+customer2+`","amount":2500,"currency":"BDT"}`),
		message(application.EventTransferCompleted, `{"transferId":"`+transfer+`","senderWalletId":"`+wallet+`","senderCustomerId":"`+customer+`","recipientWalletId":"`+wallet2+`","recipientCustomerId":"`+customer2+`","amount":2500,"currency":"BDT"}`),
		message(application.EventTransferRejected, `{"transferId":"`+transfer+`","senderWalletId":"`+wallet+`","senderCustomerId":"`+customer+`","amount":9000000,"currency":"BDT","reasonCode":"amount-over-limit"}`),
		message(application.EventPayoutRequested, `{"withdrawalId":"`+withdraw+`","walletId":"`+wallet+`","amount":5000,"currency":"BDT","beneficiaryRef":"OK-ACC-0001"}`),
		message(application.EventWithdrawalCompleted, `{"withdrawalId":"`+withdraw+`","walletId":"`+wallet+`","customerId":"`+customer+`","amount":5000,"currency":"BDT"}`),
		message(application.EventWithdrawalFailed, `{"withdrawalId":"`+withdraw+`","walletId":"`+wallet+`","customerId":"`+customer+`","amount":5000,"currency":"BDT","reasonCode":"bank-declined"}`),
		message(application.EventPayoutSucceeded, `{"payoutId":"`+payout+`","withdrawalId":"`+withdraw+`","attempts":3,"bankReference":"BANK-REF-77"}`),
		message(application.EventPayoutFailed, `{"payoutId":"`+payout+`","withdrawalId":"`+withdraw+`","attempts":5,"reasonCode":"attempts-exhausted"}`),
		message(application.EventScreeningCustomerCleared, `{"screeningId":"`+screening+`","customerId":"`+customer+`"}`),
		message(application.EventScreeningCustomerFlagged, `{"screeningId":"`+screening+`","customerId":"`+customer+`","reasonCode":"sanctions-match"}`),
		message(application.EventScreeningTransferCleared, `{"screeningId":"`+screening+`","transferId":"`+transfer+`"}`),
		message(application.EventScreeningTransferFlagged, `{"screeningId":"`+screening+`","transferId":"`+transfer+`","reasonCode":"recipient-flagged"}`),
	)
	if len(result.Rejected) != 0 || result.Skipped != 0 || result.Stored != 20 {
		t.Fatalf("result = %+v", result)
	}
	b := store.all()

	if n := len(b.CustomerEvents); n != 6 {
		t.Fatalf("customer events = %d", n)
	}
	created := b.CustomerEvents[0]
	if created.CustomerID != customer || created.Status != "Pending" || created.EventName != application.EventCustomerCreated {
		t.Errorf("created = %+v", created)
	}
	if want := time.Date(2026, 12, 17, 9, 30, 0, 123_000_000, time.UTC); !created.OccurredOn.Equal(want) || !created.RecordedOn.Equal(now) {
		t.Errorf("times = %v, %v", created.OccurredOn, created.RecordedOn)
	}
	if b.CustomerEvents[5].DocumentKind != "Selfie" {
		t.Errorf("document kind = %q", b.CustomerEvents[5].DocumentKind)
	}

	ops := b.WalletOperations
	if len(ops) != 6 {
		t.Fatalf("wallet operations = %d", len(ops))
	}
	if ops[0].Operation != facts.OperationWalletOpened || ops[0].OperationID != wallet || ops[0].Currency != "BDT" || ops[0].Amount != 0 {
		t.Errorf("opened = %+v", ops[0])
	}
	if ops[1].Operation != facts.OperationTopUp || ops[1].OperationID != topUp || ops[1].Amount != 150000 {
		t.Errorf("top-up = %+v", ops[1])
	}
	if ops[2].Operation != facts.OperationTransferCompleted || ops[2].OperationID != transfer || ops[2].WalletID != wallet ||
		ops[2].CounterpartyWalletID != wallet2 || ops[2].CounterpartyCustomerID != customer2 {
		t.Errorf("transfer completed = %+v", ops[2])
	}
	if ops[3].Operation != facts.OperationTransferRejected || ops[3].ReasonCode != "amount-over-limit" ||
		ops[3].CounterpartyWalletID != facts.ZeroUUID {
		t.Errorf("transfer rejected = %+v", ops[3])
	}
	if ops[5].Operation != facts.OperationWithdrawalFailed || ops[5].ReasonCode != "bank-declined" || ops[5].OperationID != withdraw {
		t.Errorf("withdrawal failed = %+v", ops[5])
	}

	if r := b.TransferRequests; len(r) != 1 || r[0].TransferID != transfer || r[0].RecipientCustomerID != customer2 || r[0].Amount != 2500 {
		t.Errorf("transfer requests = %+v", r)
	}
	if r := b.PayoutRequests; len(r) != 1 || r[0].WithdrawalID != withdraw || r[0].Amount != 5000 {
		t.Errorf("payout requests = %+v", r)
	}
	if r := b.PayoutResults; len(r) != 2 || r[0].Outcome != facts.PayoutSucceeded || r[0].Attempts != 3 ||
		r[1].Outcome != facts.PayoutFailed || r[1].ReasonCode != "attempts-exhausted" {
		t.Errorf("payout results = %+v", r)
	}
	s := b.ScreeningResults
	if len(s) != 4 || s[0].SubjectKind != facts.SubjectCustomer || s[0].Outcome != facts.ScreeningCleared ||
		s[1].Outcome != facts.ScreeningFlagged || s[1].ReasonCode != "sanctions-match" ||
		s[3].SubjectKind != facts.SubjectTransfer || s[3].SubjectID != transfer || s[3].ReasonCode != "recipient-flagged" {
		t.Errorf("screenings = %+v", s)
	}
}

// The customer's name (created/updated), the owner id (verified), the beneficiary reference (payout request) and
// the bank reference (payout result) must not reach a fact, in any field.
func TestPersonalDataAndPartnerReferencesAreDropped(t *testing.T) {
	store, _ := ingest(t,
		message(application.EventCustomerCreated, `{"customerId":"`+customer+`","firstName":"Ada","lastName":"Lovelace","status":"Pending"}`),
		message(application.EventCustomerUpdated, `{"customerId":"`+customer+`","FIRSTNAME":"Ada","LastName":"Lovelace","status":"Pending"}`),
		message(application.EventCustomerVerified, `{"customerId":"`+customer+`","ownerId":"chabi-user-secret-sub"}`),
		message(application.EventPayoutRequested, `{"withdrawalId":"`+withdraw+`","walletId":"`+wallet+`","amount":5000,"currency":"BDT","beneficiaryRef":"OK-ACC-SECRET"}`),
		message(application.EventPayoutSucceeded, `{"payoutId":"`+payout+`","withdrawalId":"`+withdraw+`","attempts":1,"bankReference":"BANK-SECRET"}`),
	)

	dump := fmt.Sprintf("%+v", store.all())
	for _, secret := range []string{"Ada", "Lovelace", "chabi-user-secret-sub", "OK-ACC-SECRET", "BANK-SECRET"} {
		if strings.Contains(dump, secret) {
			t.Errorf("a fact holds %q:\n%s", secret, dump)
		}
	}
}

func TestADuplicateWithinTheBatchIsStoredOnce(t *testing.T) {
	first := message(application.EventCustomerVerified, `{"customerId":"`+customer+`"}`)
	again := first
	again.Position.Offset = 99
	again.Headers = map[string]string{}
	for k, v := range first.Headers {
		again.Headers[k] = v
	}
	again.Headers[application.HeaderEventID] = strings.ToUpper(first.Headers[application.HeaderEventID])

	store, result := ingest(t, first, again)
	if result.Stored != 1 || result.Skipped != 1 || len(store.all().CustomerEvents) != 1 {
		t.Errorf("result = %+v", result)
	}
}

func TestUnknownEventsAreSkippedNotRejected(t *testing.T) {
	store, result := ingest(t,
		message("kyc.customer-archived.v1", `{"customerId":"`+customer+`"}`),
		message("wallet.opened.v2", `{"whatever":true}`),
	)
	if result.Skipped != 2 || len(result.Rejected) != 0 || len(store.batches) != 0 {
		t.Errorf("result = %+v, batches = %d", result, len(store.batches))
	}
}

func TestMessagesThatBreakTheContractAreRejected(t *testing.T) {
	noID := message(application.EventCustomerVerified, `{"customerId":"`+customer+`"}`)
	noID.Headers[application.HeaderEventID] = ""
	badTime := message(application.EventCustomerVerified, `{"customerId":"`+customer+`"}`)
	badTime.Headers[application.HeaderOccurredOn] = "yesterday"
	unversioned := message("kyc.customer-verified", `{"customerId":"`+customer+`"}`)

	cases := []application.Message{
		noID, badTime, unversioned,
		message(application.EventCustomerVerified, `not json`),
		message(application.EventCustomerVerified, ``),
		message(application.EventCustomerVerified, `{"customerId":"not-a-uuid"}`),
		message(application.EventWalletToppedUp, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":-5,"currency":"BDT"}`),
		message(application.EventWalletToppedUp, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":5,"currency":"taka"}`),
		message(application.EventTransferRejected, `{"transferId":"`+transfer+`","senderWalletId":"`+wallet+`","senderCustomerId":"`+customer+`","amount":5,"currency":"BDT"}`),
		message(application.EventScreeningTransferFlagged, `{"screeningId":"`+screening+`","transferId":"`+transfer+`","reasonCode":"Matched Ada Lovelace"}`),
		message(application.EventCustomerCreated, `{"customerId":"`+customer+`","status":"Pending; Ada Lovelace"}`),
		message(application.EventPayoutFailed, `{"payoutId":"`+payout+`","withdrawalId":"`+withdraw+`","attempts":-1,"reasonCode":"bank-declined"}`),
	}
	good := message(application.EventCustomerVerified, `{"customerId":"`+customer+`"}`)

	store, result := ingest(t, append(cases, good)...)
	if len(result.Rejected) != len(cases) {
		t.Fatalf("rejected = %d, want %d: %+v", len(result.Rejected), len(cases), result.Rejected)
	}
	for _, r := range result.Rejected {
		if !errors.Is(r.Reason, facts.ErrInvalidEvent) {
			t.Errorf("reason = %v, want ErrInvalidEvent", r.Reason)
		}
	}
	if result.Stored != 1 || len(store.all().CustomerEvents) != 1 {
		t.Errorf("stored = %d, want only the valid one", result.Stored)
	}
}

func TestIngestReturnsTheStoreError(t *testing.T) {
	store := &fakeStore{err: errors.New("clickhouse down")}
	_, err := application.NewIngestor(store, nil).Ingest(context.Background(),
		[]application.Message{message(application.EventCustomerVerified, `{"customerId":"`+customer+`"}`)})
	if !errors.Is(err, store.err) {
		t.Fatalf("err = %v, want the store error", err)
	}
}

func TestIngestDoesNotCallTheStoreWhenNothingIsKept(t *testing.T) {
	store, _ := ingest(t, message("kyc.customer-archived.v1", `{}`))
	if len(store.batches) != 0 {
		t.Errorf("appends = %d, want 0", len(store.batches))
	}
}

func TestADeclinedTopUpIsAWalletOperationWithItsReason(t *testing.T) {
	store, result := ingest(t,
		message(application.EventTopUpDeclined, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":150000,"currency":"BDT","reasonCode":"card-declined"}`),
		message(application.EventTopUpDeclined, `{"walletId":"`+wallet+`","customerId":"`+customer+`","topUpId":"`+topUp+`","amount":150000,"currency":"BDT"}`),
	)
	if result.Stored != 1 || len(result.Rejected) != 1 {
		t.Fatalf("result = %+v (a decline without its reason code must be rejected)", result)
	}
	ops := store.all().WalletOperations
	if len(ops) != 1 || ops[0].Operation != facts.OperationTopUpDeclined || ops[0].OperationID != topUp ||
		ops[0].ReasonCode != "card-declined" || ops[0].Amount != 150000 {
		t.Errorf("declined top-up = %+v", ops)
	}
}
