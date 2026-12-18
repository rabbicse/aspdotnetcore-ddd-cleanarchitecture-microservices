using System.Text.RegularExpressions;
using Payout.Domain.SeedWork;

namespace Payout.Domain.Payouts;

/// <summary>
/// One payout of one withdrawal to the bank: the sole authority on its lifecycle.
/// <c>Pending</c> (attempts against the bank, with retries after transient failures) <c>→ Succeeded | Failed</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One payout per withdrawal: <see cref="WithdrawalId"/> is Wallet's idempotency key (unique in the database).</item>
/// <item>The payout's own id (the payoutId) is the bank's idempotency key, so a retried request (after a timeout
/// whose request did reach the bank) never pays twice. The bank is reached only through Kafka: an attempt raises
/// <see cref="PayoutBankPaymentRequestedDomainEvent"/> (topic <c>partners.bank-payment-requests</c>) and waits until
/// <see cref="AnswerDueAt"/> for the answer on <c>partners.bank-payment-results</c>.</item>
/// <item>An attempt is counted when it starts (<see cref="BeginAttempt"/>), so an attempt cut short by a crash counts
/// too, and a payout that keeps crashing its worker still runs out of attempts.</item>
/// <item>A permanent decline is never retried; transient failures are retried by <see cref="PayoutRetryPolicy"/>.</item>
/// <item>An attempt whose outcome is unknown (no answer by <see cref="AnswerDueAt"/>, an unexpected error) may have paid. Such a
/// payout never fails: it is retried with the same idempotency key, past <see cref="PayoutRetryPolicy.MaxAttempts"/>
/// if need be, until the bank gives a definitive answer (<see cref="OutcomeUnknown"/>). Only a definitive "not
/// processed" (503) on the last attempt fails it with <see cref="PayoutFailureReasons.AttemptsExhausted"/>; failing on
/// a timeout would release Wallet's hold for money the bank may have paid out.</item>
/// </list>
/// </remarks>
public sealed partial class Payout : AggregateRoot<Guid>
{
    /// <summary>Longest accepted beneficiary reference (an opaque id from Wallet, not an account number).</summary>
    public const int MaxBeneficiaryRefLength = 128;

    /// <summary>Longest stored error or reference code.</summary>
    public const int MaxCodeLength = 64;

    /// <summary>Required by EF Core.</summary>
    private Payout()
    {
        Currency = string.Empty;
        BeneficiaryRef = string.Empty;
    }

    private Payout(Guid id, Guid withdrawalId, Guid walletId, long amount, string currency, string beneficiaryRef, DateTime now)
        : base(id)
    {
        WithdrawalId = withdrawalId;
        WalletId = walletId;
        Amount = amount;
        Currency = currency;
        BeneficiaryRef = beneficiaryRef;
        Status = PayoutStatus.Pending;
        NextAttemptAt = now;
        CreatedAt = now;
        UpdatedAt = now;
    }

    /// <summary>The withdrawal being paid out (Wallet's id, and the partition key of the results).</summary>
    public Guid WithdrawalId { get; private set; }

    /// <summary>The wallet the funds are held in.</summary>
    public Guid WalletId { get; private set; }

    /// <summary>The amount in minor units (for example poisha), always positive.</summary>
    public long Amount { get; private set; }

    /// <summary>ISO 4217 code, upper case.</summary>
    public string Currency { get; private set; }

    /// <summary>Opaque reference to the destination the customer registered in Wallet. Never logged in full.</summary>
    public string BeneficiaryRef { get; private set; }

    public PayoutStatus Status { get; private set; }

    /// <summary>Attempts started against the bank so far.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the payout is due for its next attempt; <see langword="null"/> once it is final.</summary>
    public DateTime? NextAttemptAt { get; private set; }

    /// <summary>The bank's reference for the accepted payout (set when it succeeded).</summary>
    public string? BankReference { get; private set; }

    /// <summary>Why it failed (<see cref="PayoutFailureReasons"/>; set when it failed).</summary>
    public string? FailureReason { get; private set; }

    /// <summary>The bank's last error: <c>timeout</c>, <c>unavailable</c>, or a decline code such as <c>account-closed</c>.</summary>
    public string? LastError { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime UpdatedAt { get; private set; }

    /// <summary>When the payout reached its final status.</summary>
    public DateTime? CompletedAt { get; private set; }

    /// <summary>
    /// <see langword="true"/> while the last attempt has no definitive answer from the bank: it started and then timed
    /// out, broke off with an unexpected error, or its processor died mid-call. The bank may have paid, so the payout
    /// is not failed but asked again with the same idempotency key.
    /// </summary>
    public bool OutcomeUnknown { get; private set; }

    /// <summary>
    /// While an attempt's request is out and unanswered: until when the bank's answer is awaited. Past it, without an
    /// answer, the attempt's outcome is unknown (<see cref="RecordUnknownOutcome"/>, a timeout) and the payout is asked
    /// again after the backoff. <see langword="null"/> when no answer is awaited.
    /// </summary>
    public DateTime? AnswerDueAt { get; private set; }

    /// <summary>An attempt's request is out and its answer still awaited.</summary>
    public bool IsAwaitingAnswer => AnswerDueAt is not null;

    public bool IsFinal => Status is PayoutStatus.Succeeded or PayoutStatus.Failed;

    /// <summary>Records a payout request. It is due at once.</summary>
    /// <exception cref="DomainException">The amount, currency or beneficiary reference is not valid.</exception>
    public static Payout Request(
        Guid id, Guid withdrawalId, Guid walletId, long amount, string currency, string beneficiaryRef, DateTime now)
    {
        if (id == Guid.Empty || withdrawalId == Guid.Empty || walletId == Guid.Empty)
        {
            throw new DomainException("A payout needs its own id, the withdrawal id and the wallet id.");
        }

        if (amount <= 0)
        {
            throw new DomainException("A payout amount must be positive.");
        }

        if (currency is null || !CurrencyCode().IsMatch(currency))
        {
            throw new DomainException("The currency must be an ISO 4217 code (three upper-case letters).");
        }

        if (string.IsNullOrWhiteSpace(beneficiaryRef) || beneficiaryRef.Length > MaxBeneficiaryRefLength)
        {
            throw new DomainException($"The beneficiary reference must be 1 to {MaxBeneficiaryRefLength} characters.");
        }

        var payout = new Payout(id, withdrawalId, walletId, amount, currency, beneficiaryRef, now);
        payout.AddDomainEvent(new PayoutRequestedDomainEvent(id, withdrawalId, now));
        return payout;
    }

    /// <summary>Whether an attempt may start now.</summary>
    public bool IsDue(DateTime now) => Status == PayoutStatus.Pending && NextAttemptAt <= now;

    /// <summary>
    /// Starts an attempt against the bank (counted now, and its outcome unknown until the bank answers): raises
    /// <see cref="PayoutBankPaymentRequestedDomainEvent"/> (the request, with the payout id as idempotency key) and
    /// awaits the answer until <paramref name="answerTimeout"/> from now (<see cref="AnswerDueAt"/>, which is also when
    /// the payout is due again, to notice a missing answer). Past the policy's attempts an attempt starts only to
    /// resolve an unknown outcome (an earlier attempt got no answer, and the bank may have paid); with every earlier
    /// answer definitive the payout fails with <see cref="PayoutFailureReasons.AttemptsExhausted"/> instead.
    /// </summary>
    /// <returns><see langword="true"/> if the request is out; <see langword="false"/> if the payout just failed.</returns>
    /// <exception cref="DomainException">The payout is final already, or an answer is still awaited.</exception>
    public bool BeginAttempt(DateTime now, PayoutRetryPolicy policy, TimeSpan answerTimeout)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(answerTimeout, TimeSpan.Zero);
        EnsurePending();
        if (IsAwaitingAnswer)
        {
            throw new DomainException("The answer to the last attempt is still awaited.");
        }

        if (Attempts >= policy.MaxAttempts && !OutcomeUnknown)
        {
            Fail(PayoutFailureReasons.AttemptsExhausted, now);
            return false;
        }

        Attempts++;
        OutcomeUnknown = true;
        AnswerDueAt = now + answerTimeout;
        NextAttemptAt = AnswerDueAt;
        UpdatedAt = now;
        AddDomainEvent(new PayoutBankPaymentRequestedDomainEvent(
            Id, WithdrawalId, Attempts, Amount, Currency, BeneficiaryRef, now));
        return true;
    }

    /// <summary>The bank accepted the payout.</summary>
    public void Succeed(string bankReference, DateTime now)
    {
        EnsureAttemptStarted();
        if (string.IsNullOrWhiteSpace(bankReference) || bankReference.Length > MaxCodeLength)
        {
            throw new DomainException($"The bank reference must be 1 to {MaxCodeLength} characters.");
        }

        Status = PayoutStatus.Succeeded;
        OutcomeUnknown = false;
        AnswerDueAt = null;
        BankReference = bankReference;
        NextAttemptAt = null;
        UpdatedAt = now;
        CompletedAt = now;
        AddDomainEvent(new PayoutSucceededDomainEvent(Id, WithdrawalId, Attempts, bankReference, now));
    }

    /// <summary>The bank declined the payout for good (<paramref name="bankCode"/>, e.g. <c>account-closed</c>): no retry.</summary>
    public void Decline(string bankCode, DateTime now)
    {
        EnsureAttemptStarted();
        LastError = Code(bankCode);
        OutcomeUnknown = false;
        Fail(PayoutFailureReasons.BankDeclined, now);
    }

    /// <summary>
    /// The bank answered that it did not process the payout and to try later (<paramref name="errorCode"/>, e.g.
    /// <c>unavailable</c>, a 503): a definitive "not paid". The payout is due again after the policy's backoff, or fails
    /// with <see cref="PayoutFailureReasons.AttemptsExhausted"/> if this was the last attempt.
    /// </summary>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c> for the jitter.</param>
    public void FailTransiently(string errorCode, DateTime now, PayoutRetryPolicy policy, double randomSample)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAttemptStarted();
        LastError = Code(errorCode);
        OutcomeUnknown = false;

        if (Attempts >= policy.MaxAttempts)
        {
            Fail(PayoutFailureReasons.AttemptsExhausted, now);
            return;
        }

        ScheduleRetry(now, policy, randomSample);
    }

    /// <summary>
    /// The bank answered "not processed, try later" (a 503) for attempt <paramref name="attempt"/>. Such an answer
    /// holds for its attempt only: it is applied (<see cref="FailTransiently"/>) when it is about the latest attempt and
    /// that attempt's outcome is still unknown; an answer about an older attempt, or one that arrives after another
    /// answer, is stale and changes nothing.
    /// </summary>
    /// <returns><see langword="true"/> if applied; <see langword="false"/> if stale.</returns>
    public bool ApplyUnavailable(int attempt, string errorCode, DateTime now, PayoutRetryPolicy policy, double randomSample)
    {
        EnsurePending();
        if (attempt != Attempts || !OutcomeUnknown)
        {
            return false;
        }

        FailTransiently(errorCode, now, policy, randomSample);
        return true;
    }

    /// <summary>
    /// The attempt ended without a definitive answer (<paramref name="errorCode"/>: <c>timeout</c>, <c>error</c>): the
    /// bank may or may not have paid. The payout stays pending and is asked again with the same idempotency key after
    /// the policy's backoff (capped at its <see cref="PayoutRetryPolicy.MaxDelay"/>), even past
    /// <see cref="PayoutRetryPolicy.MaxAttempts"/>: it never fails on an unknown outcome.
    /// </summary>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c> for the jitter.</param>
    public void RecordUnknownOutcome(string errorCode, DateTime now, PayoutRetryPolicy policy, double randomSample)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAttemptStarted();
        LastError = Code(errorCode);
        OutcomeUnknown = true;
        ScheduleRetry(now, policy, randomSample);
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    private void ScheduleRetry(DateTime now, PayoutRetryPolicy policy, double randomSample)
    {
        AnswerDueAt = null;
        var next = now + policy.DelayAfter(Attempts, randomSample);
        NextAttemptAt = next;
        UpdatedAt = now;
        AddDomainEvent(new PayoutAttemptFailedDomainEvent(Id, WithdrawalId, Attempts, LastError!, next, now));
    }

    private void Fail(string reason, DateTime now)
    {
        Status = PayoutStatus.Failed;
        FailureReason = reason;
        AnswerDueAt = null;
        NextAttemptAt = null;
        UpdatedAt = now;
        CompletedAt = now;
        AddDomainEvent(new PayoutFailedDomainEvent(Id, WithdrawalId, Attempts, reason, now));
    }

    private void EnsurePending()
    {
        if (Status != PayoutStatus.Pending)
        {
            throw new DomainException($"The payout is {Status} already.");
        }
    }

    private void EnsureAttemptStarted()
    {
        EnsurePending();
        if (Attempts == 0)
        {
            throw new DomainException("No attempt has been started.");
        }
    }

    private static string Code(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new DomainException("An error code is required.");
        }

        return code.Length > MaxCodeLength ? code[..MaxCodeLength] : code;
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyCode();
}
