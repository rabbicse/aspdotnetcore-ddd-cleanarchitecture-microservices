namespace Payout.Domain.Payouts;

/// <summary>What the bank answered (topic <c>partners.bank-payment-results</c>, docs/events.md).</summary>
public enum BankOutcome
{
    /// <summary>Paid (<c>partners.bank-payment-accepted.v1</c>). Definitive for the idempotency key.</summary>
    Accepted,

    /// <summary>Refused for good (<c>partners.bank-payment-declined.v1</c>, e.g. <c>account-closed</c>). Definitive
    /// for the key; never retried.</summary>
    Declined,

    /// <summary>Not processed (<c>partners.bank-payment-unavailable.v1</c>, a 503): nothing was paid for that attempt.
    /// Retried later.</summary>
    Unavailable,
}

/// <summary>What <see cref="Payout.ApplyBankAnswer"/> made of an answer.</summary>
public enum BankAnswerOutcome
{
    /// <summary>The payout changed: succeeded, failed, or due again after the backoff (a 503).</summary>
    Applied,

    /// <summary>The payout is final already with the same outcome (a redelivered or re-sent answer): nothing changed.</summary>
    Ignored,

    /// <summary>The payout is final already with another outcome (accepted after it failed, declined after it
    /// succeeded, another bank reference): nothing changed, the published outcome stands. Worth a warning.</summary>
    Contradicting,

    /// <summary>The answer is about an older attempt, or an attempt that has an answer already (a 503 only holds for the
    /// latest attempt whose outcome is unknown), or no attempt was ever started: nothing changed.</summary>
    Stale,
}

/// <summary>What <see cref="Payout.Advance"/> did with a payout the processor holds.</summary>
public enum PayoutAdvance
{
    /// <summary>Not due (or final): nothing changed.</summary>
    NotDue,

    /// <summary>An attempt started: its request to the bank is raised, its answer awaited until the deadline.</summary>
    Requested,

    /// <summary>An attempt started past the policy's attempts, only to resolve an earlier unknown outcome (the bank
    /// may have paid), with the same idempotency key.</summary>
    RequestedToResolve,

    /// <summary>The deadline passed without an answer: the outcome is unknown (<see cref="PayoutErrorCodes.Timeout"/>),
    /// asked again after the backoff.</summary>
    TimedOut,

    /// <summary>Out of attempts with every answer definitive: failed (<see cref="PayoutFailureReasons.AttemptsExhausted"/>).</summary>
    Failed,
}
