using Mehedi.EventBus;

namespace Screening.Application.IntegrationEvents.Consumed;

// Screening's copies of the events it consumes. Services share no code: these records follow the wire names and
// payloads in docs/events.md. Events on these topics that are not declared here are skipped by the dispatcher.
// The two KYC events carry the customer's name, the only personal data in any event: Screening owns its retention,
// and never logs it.

/// <summary><c>kyc.customer-created.v1</c> on <c>kyc.customers</c>: screen the new customer's name.</summary>
[EventName("kyc.customer-created.v1")]
public sealed record CustomerCreatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : IntegrationEvent;

/// <summary><c>kyc.customer-updated.v1</c> on <c>kyc.customers</c>: the details changed, screen the name again.</summary>
[EventName("kyc.customer-updated.v1")]
public sealed record CustomerUpdatedIntegrationEvent(Guid CustomerId, string FirstName, string LastName, string Status)
    : IntegrationEvent;

/// <summary>
/// <c>kyc.customer-deleted.v1</c> on <c>kyc.customers</c> (ids only): the customer was deleted, so Screening erases the
/// names it stored for them at once instead of waiting for the 30-day purge.
/// </summary>
[EventName("kyc.customer-deleted.v1")]
public sealed record CustomerDeletedIntegrationEvent(Guid CustomerId) : IntegrationEvent;

/// <summary><c>wallet.transfer-screening-requested.v1</c> on <c>screening.requests</c>: screen a transfer.</summary>
[EventName("wallet.transfer-screening-requested.v1")]
public sealed record TransferScreeningRequestedIntegrationEvent(
    Guid TransferId, Guid SenderWalletId, Guid SenderCustomerId, Guid RecipientWalletId, Guid RecipientCustomerId,
    long Amount, string Currency) : IntegrationEvent;
