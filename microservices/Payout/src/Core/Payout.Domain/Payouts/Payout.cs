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
/// <item>Three entry points decide everything: <see cref="Request"/> (a request that can never be paid fails at once,
/// <see cref="PayoutFailureReasons.InvalidRequest"/>, so Wallet's saga can compensate), <see cref="Advance"/> (the
/// processor: start an attempt, or record that its deadline passed) and <see cref="ApplyBankAnswer"/> (the bank's
/// answers: applied, ignored when repeated, reported when contradicting or stale). Handlers load, call one, save.</item>
/// <item>Every change bumps <see cref="Version"/>, the optimistic concurrency token: two changes from the same read
/// cannot both be saved.</item>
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
        Version = 1;
    }

    /// <summary>The withdrawal being paid out (Wallet's id, and the partition key of the results).</summary>
    public Guid WithdrawalId { get; private set; }

    /// <summary>The wallet the funds are held in.</summary>
    public Guid WalletId { get; private set; }

    /// <summary>The amount in minor units (for example poisha): positive, unless the request was refused
    /// (<see cref="PayoutFailureReasons.InvalidRequest"/>), which keeps the amount as asked.</summary>
    public long Amount { get; private set; }

    /// <summary>ISO 4217 code, upper case; empty for a request refused for its currency.</summary>
    public string Currency { get; private set; }

    /// <summary>Opaque reference to the destination the customer registered in Wallet. Never logged in full. Empty for a
    /// request refused for its beneficiary reference.</summary>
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

    /// <summary>The last error: <c>timeout</c> (<see cref="PayoutErrorCodes"/>), the bank's <c>unavailable</c> or a decline
    /// code such as <c>account-closed</c>, or the rule a refused request broke (<c>invalid-amount</c>, …).</summary>
    public string? LastError { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime UpdatedAt { get; private set; }

    /// <summary>When the payout reached its final status.</summary>
    public DateTime? CompletedAt { get; private set; }

    /// <summary>
    /// Bumped by every change: the optimistic concurrency token (column <c>version</c>). A save made from an older read
    /// changes no row and fails (<see cref="ConcurrencyConflictException"/>). The processor's lease token is a second,
    /// separate check that only fences claims.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// <see langword="true"/> while the last attempt has no definitive answer from the bank: it started and then timed
    /// out, broke off with an unexpected error, or its processor died mid-call. The bank may have paid, so the payout
    /// is not failed but asked again with the same idempotency key.
    /// </summary>
    public bool OutcomeUnknown { get; private set; }

    /// <summary>
    /// While an attempt's request is out and unanswered: until when the bank's answer is awaited. Past it, without an
    /// answer, the attempt's outcome is unknown (<see cref="Advance"/> records a timeout) and the payout is asked
    /// again after the backoff. <see langword="null"/> when no answer is awaited.
    /// </summary>
    public DateTime? AnswerDueAt { get; private set; }

    /// <summary>An attempt's request is out and its answer still awaited.</summary>
    public bool IsAwaitingAnswer => AnswerDueAt is not null;

    public bool IsFinal => Status is PayoutStatus.Succeeded or PayoutStatus.Failed;

    /// <summary>
    /// Records a payout request. A valid one is pending and due at once. One that can never be paid (no wallet, a
    /// non-positive amount, a bad currency, an empty or too long beneficiary reference) is failed at once with
    /// <see cref="PayoutFailureReasons.InvalidRequest"/> (raising <see cref="PayoutFailedDomainEvent"/>, so
    /// <c>payout.failed.v1</c> goes out and Wallet releases the hold) instead of being refused: refusing it would leave
    /// the withdrawal's hold open forever. The broken rule is kept in <see cref="LastError"/>; a value that breaks its
    /// rule is not stored (empty instead), the bank is never asked.
    /// </summary>
    /// <exception cref="DomainException">The payout id or the withdrawal id is empty: nobody could be told.</exception>
    public static Payout Request(
        Guid id, Guid withdrawalId, Guid walletId, long amount, string currency, string beneficiaryRef, DateTime now)
    {
        if (id == Guid.Empty || withdrawalId == Guid.Empty)
        {
            throw new DomainException("A payout needs its own id and the withdrawal id.");
        }

        var invalid = BrokenRule(walletId, amount, currency, beneficiaryRef);
        var payout = new Payout(
            id,
            withdrawalId,
            walletId,
            amount,
            IsCurrency(currency) ? currency : string.Empty,
            IsBeneficiaryRef(beneficiaryRef) ? beneficiaryRef : string.Empty,
            now);
        payout.AddDomainEvent(new PayoutRequestedDomainEvent(id, withdrawalId, now));

        if (invalid is not null)
        {
            payout.LastError = invalid;
            payout.Fail(PayoutFailureReasons.InvalidRequest, now);
        }

        return payout;
    }

    /// <summary>
    /// The first rule a payout request breaks, as a <see cref="PayoutErrorCodes"/> code, or <see langword="null"/> if
    /// it can be paid.
    /// </summary>
    public static string? BrokenRule(Guid walletId, long amount, string? currency, string? beneficiaryRef)
    {
        if (walletId == Guid.Empty)
        {
            return PayoutErrorCodes.InvalidWalletId;
        }

        if (amount <= 0)
        {
            return PayoutErrorCodes.InvalidAmount;
        }

        if (!IsCurrency(currency))
        {
            return PayoutErrorCodes.InvalidCurrency;
        }

        return IsBeneficiaryRef(beneficiaryRef) ? null : PayoutErrorCodes.InvalidBeneficiaryRef;
    }

    /// <summary>Whether an attempt may start now.</summary>
    public bool IsDue(DateTime now) => Status == PayoutStatus.Pending && NextAttemptAt <= now;

    /// <summary>
    /// Moves a payout the processor holds on, if it is due: when the deadline of the attempt out has passed without an
    /// answer, the outcome is unknown (the bank may have paid): <see cref="LastError"/> becomes
    /// <see cref="PayoutErrorCodes.Timeout"/> and the payout is asked again after the policy's backoff, never failed on
    /// it. Otherwise an attempt starts (<see cref="PayoutBankPaymentRequestedDomainEvent"/>, the answer awaited until
    /// <paramref name="answerTimeout"/> from now), or, out of attempts with every answer definitive, the payout fails
    /// with <see cref="PayoutFailureReasons.AttemptsExhausted"/>.
    /// </summary>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c> for the jitter of a timeout's backoff.</param>
    /// <returns>What happened; <see cref="PayoutAdvance.NotDue"/> (nothing changed) for a payout that is not due or final.</returns>
    public PayoutAdvance Advance(DateTime now, PayoutRetryPolicy policy, TimeSpan answerTimeout, double randomSample)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(answerTimeout, TimeSpan.Zero);
        if (!IsDue(now))
        {
            return PayoutAdvance.NotDue;
        }

        if (IsAwaitingAnswer)
        {
            // Due while awaiting an answer means the deadline passed: the bank may have paid. Same key, later.
            RecordUnknownOutcome(PayoutErrorCodes.Timeout, now, policy, randomSample);
            return PayoutAdvance.TimedOut;
        }

        var resolving = OutcomeUnknown && Attempts >= policy.MaxAttempts;
        if (!BeginAttempt(now, policy, answerTimeout))
        {
            return PayoutAdvance.Failed;
        }

        return resolving ? PayoutAdvance.RequestedToResolve : PayoutAdvance.Requested;
    }

    /// <summary>
    /// Applies the bank's answer about <paramref name="attempt"/>. Accepted and declined are definitive for the
    /// idempotency key, so they settle a pending payout whatever attempt they name (an answer re-sent for a later
    /// attempt, or one that arrives after the deadline); a 503 (<see cref="BankOutcome.Unavailable"/>) holds only for the
    /// latest attempt whose outcome is still unknown, and makes the payout due again after the backoff (or fails it with
    /// <see cref="PayoutFailureReasons.AttemptsExhausted"/> after the last attempt). On a final payout nothing changes:
    /// the same outcome again is <see cref="BankAnswerOutcome.Ignored"/>, another one
    /// <see cref="BankAnswerOutcome.Contradicting"/> (an outcome that left the service is never reopened).
    /// </summary>
    /// <param name="detail">The bank's reference when accepted; its code otherwise (<c>account-closed</c>,
    /// <c>unavailable</c>). A code longer than <see cref="MaxCodeLength"/> is cut to it: it is the bank's, kept for
    /// operators only, and refusing it would leave a settled payout pending.</param>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c> for the jitter of a 503's backoff.</param>
    /// <exception cref="DomainException">An acceptance without a usable bank reference (empty, or longer than
    /// <see cref="MaxCodeLength"/>), or a decline or 503 without a code.</exception>
    public BankAnswerOutcome ApplyBankAnswer(
        int attempt, BankOutcome outcome, string detail, DateTime now, PayoutRetryPolicy policy, double randomSample)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (IsFinal)
        {
            return outcome switch
            {
                BankOutcome.Accepted when Status == PayoutStatus.Succeeded && BankReference == detail => BankAnswerOutcome.Ignored,
                BankOutcome.Declined when Status == PayoutStatus.Failed => BankAnswerOutcome.Ignored,
                BankOutcome.Unavailable => BankAnswerOutcome.Stale,
                _ => BankAnswerOutcome.Contradicting,
            };
        }

        if (Attempts == 0)
        {
            return BankAnswerOutcome.Stale; // nothing was asked yet: not an answer to this payout's requests
        }

        switch (outcome)
        {
            case BankOutcome.Accepted:
                Succeed(detail, now);
                return BankAnswerOutcome.Applied;
            case BankOutcome.Declined:
                Decline(detail, now);
                return BankAnswerOutcome.Applied;
            case BankOutcome.Unavailable:
                if (attempt != Attempts || !OutcomeUnknown)
                {
                    return BankAnswerOutcome.Stale;
                }

                FailTransiently(detail, now, policy, randomSample);
                return BankAnswerOutcome.Applied;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown bank outcome.");
        }
    }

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
    private bool BeginAttempt(DateTime now, PayoutRetryPolicy policy, TimeSpan answerTimeout)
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
        Changed(now);
        AddDomainEvent(new PayoutBankPaymentRequestedDomainEvent(
            Id, WithdrawalId, Attempts, Amount, Currency, BeneficiaryRef, now));
        return true;
    }

    /// <summary>The bank accepted the payout.</summary>
    private void Succeed(string bankReference, DateTime now)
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
        CompletedAt = now;
        Changed(now);
        AddDomainEvent(new PayoutSucceededDomainEvent(Id, WithdrawalId, Attempts, bankReference, now));
    }

    /// <summary>The bank declined the payout for good (<paramref name="bankCode"/>, e.g. <c>account-closed</c>): no retry.</summary>
    private void Decline(string bankCode, DateTime now)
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
    private void FailTransiently(string errorCode, DateTime now, PayoutRetryPolicy policy, double randomSample)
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
    /// The attempt ended without a definitive answer (<paramref name="errorCode"/>: <c>timeout</c>, <c>error</c>): the
    /// bank may or may not have paid. The payout stays pending and is asked again with the same idempotency key after
    /// the policy's backoff (capped at its <see cref="PayoutRetryPolicy.MaxDelay"/>), even past
    /// <see cref="PayoutRetryPolicy.MaxAttempts"/>: it never fails on an unknown outcome.
    /// </summary>
    /// <param name="randomSample">A uniform random number in <c>[0, 1)</c> for the jitter.</param>
    private void RecordUnknownOutcome(string errorCode, DateTime now, PayoutRetryPolicy policy, double randomSample)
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
        Changed(now);
        AddDomainEvent(new PayoutAttemptFailedDomainEvent(Id, WithdrawalId, Attempts, LastError!, next, now));
    }

    private void Fail(string reason, DateTime now)
    {
        Status = PayoutStatus.Failed;
        FailureReason = reason;
        AnswerDueAt = null;
        NextAttemptAt = null;
        CompletedAt = now;
        Changed(now);
        AddDomainEvent(new PayoutFailedDomainEvent(Id, WithdrawalId, Attempts, reason, now));
    }

    private void Changed(DateTime now)
    {
        UpdatedAt = now;
        Version++;
    }

    private static bool IsCurrency(string? currency) => currency is not null && CurrencyCode().IsMatch(currency);

    private static bool IsBeneficiaryRef(string? beneficiaryRef) =>
        !string.IsNullOrWhiteSpace(beneficiaryRef) && beneficiaryRef.Length <= MaxBeneficiaryRefLength;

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

    [GeneratedRegex(@"^[A-Z]{3}\z")]
    private static partial Regex CurrencyCode();
}
