namespace Wallet.Application.Sagas;

/// <summary>
/// Timeouts and monitoring of Wallet's sagas (configuration section <c>Sagas</c>, read by Wallet.Worker).
/// </summary>
/// <remarks>
/// Only the transfer saga has a timeout: Screening's silence moves no money, so the hold can be released safely.
/// Withdrawals and top-ups have none on purpose: the bank may still pay out a withdrawal, and the card gateway may
/// have charged a top-up whose answer is still on its way, so releasing or failing either on a timer could pay twice
/// or keep a customer's money. A pending top-up's charge is asked for again instead (<see cref="TopUpResendAfter"/>,
/// at most <see cref="TopUpMaxResends"/> times; the gateway is idempotent on the top-up id and re-sends the answer it
/// kept), and both are counted (<see cref="Monitoring"/>) and alerted on.
/// </remarks>
public sealed class SagaOptions
{
    public const string SectionName = "Sagas";

    /// <summary>How long a transfer may wait for Screening before it is rejected (<c>screening-timeout</c>). Default 10 minutes.</summary>
    public TimeSpan TransferTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The sweep that rejects timed-out transfers (<c>Sagas:TimeoutSweep</c>).</summary>
    public TimeoutSweepOptions TimeoutSweep { get; set; } = new();

    /// <summary>
    /// How long a pending top-up waits for the card gateway's answer, since its charge was last asked for, before the
    /// charge is asked for again (<c>wallet.card-charge-requested.v1</c>, same top-up id and amount). Default 5 minutes.
    /// </summary>
    public TimeSpan TopUpResendAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How many times a pending top-up's charge is asked for again at most (default 3); then it is only alerted on.</summary>
    public int TopUpMaxResends { get; set; } = 3;

    /// <summary>The sweep that asks again for pending top-ups' charges (<c>Sagas:TopUpResendSweep</c>).</summary>
    public TimeoutSweepOptions TopUpResendSweep { get; set; } = new();

    /// <summary>
    /// How long a transfer settling in two legs waits for the credit leg's answer, since the credit was last asked for,
    /// before it is asked for again (<c>wallet.transfer-credit-requested.v1</c>, same payload). Default 2 minutes. A
    /// settling transfer is never reversed on a timer: the credit may have happened and only its answer be late.
    /// </summary>
    public TimeSpan TransferCreditResendAfter { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How many times a settling transfer's credit is asked for again at most (default 5); then it is only alerted on.</summary>
    public int TransferCreditMaxResends { get; set; } = 5;

    /// <summary>The sweep that asks again for settling transfers' credits (<c>Sagas:TransferCreditResendSweep</c>).</summary>
    public TimeoutSweepOptions TransferCreditResendSweep { get; set; } = new();

    /// <summary>The stuck-saga and clearing reconciliation metrics (<c>Sagas:Monitoring</c>).</summary>
    public SagaMonitoringOptions Monitoring { get; set; } = new();
}

/// <summary>
/// A periodic sweep of Wallet.Worker: the transfers past <see cref="SagaOptions.TransferTimeout"/>
/// (<c>Sagas:TimeoutSweep</c>), or the top-ups past <see cref="SagaOptions.TopUpResendAfter"/>
/// (<c>Sagas:TopUpResendSweep</c>).
/// </summary>
public sealed class TimeoutSweepOptions
{
    /// <summary>Runs the sweep in Wallet.Worker. Off in Testing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The pause between two sweeps (default 30 seconds).</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Sagas handled per sweep at most (default 100); a full batch sweeps again at once.</summary>
    public int BatchSize { get; set; } = 100;
}

/// <summary>
/// The stuck-saga metrics (<c>Sagas:Monitoring</c>): Wallet.Worker counts the pending top-ups and withdrawals every
/// <see cref="Interval"/> and reports the ones pending longer than their threshold (alerts <c>TopUpsStuckPending</c>
/// and <c>WithdrawalsStuckPending</c>, devops/observability/alerts/wallet.rules.yml).
/// </summary>
public sealed class SagaMonitoringOptions
{
    /// <summary>Runs the periodic count in Wallet.Worker. Off in Testing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often the pending sagas are counted. The gauges report the latest count.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A top-up pending (no answer from the card gateway) longer than this counts as stuck. Default 5 minutes.</summary>
    public TimeSpan TopUpStuckAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A withdrawal waiting for Payout longer than this counts as stuck (its hold stays open). Default 30 minutes: more
    /// than Payout's own <c>StuckAfter</c>, so a payout stuck at the bank alerts in Payout first.
    /// </summary>
    public TimeSpan WithdrawalStuckAfter { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A transfer settling (debit leg done, no answer from the credit leg) longer than this counts as stuck (alert
    /// <c>TransfersStuckSettling</c>). Default 10 minutes: past a few credit re-asks.
    /// </summary>
    public TimeSpan TransferSettlingStuckAfter { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>The pending top-ups and withdrawals at one moment, for the stuck-saga metrics.</summary>
/// <param name="TopUpsPending">Top-ups waiting for the card gateway's answer.</param>
/// <param name="TopUpsStuck">Of those, the ones requested at or before the top-up cutoff.</param>
/// <param name="OldestTopUpRequestedAt">When the oldest pending top-up was requested (UTC); null if none.</param>
/// <param name="WithdrawalsPending">Withdrawals waiting for Payout (<c>PayoutPending</c>), each with an open hold.</param>
/// <param name="WithdrawalsStuck">Of those, the ones requested at or before the withdrawal cutoff.</param>
/// <param name="OldestWithdrawalRequestedAt">When the oldest pending withdrawal was requested (UTC); null if none.</param>
public sealed record PendingSagaStatistics(
    int TopUpsPending,
    int TopUpsStuck,
    DateTime? OldestTopUpRequestedAt,
    int WithdrawalsPending,
    int WithdrawalsStuck,
    DateTime? OldestWithdrawalRequestedAt)
{
    public static readonly PendingSagaStatistics None = new(0, 0, null, 0, 0, null);
}

/// <summary>Reads <see cref="PendingSagaStatistics"/>: two cheap aggregate queries over the pending sagas.</summary>
public interface IPendingSagaStatisticsReader
{
    /// <param name="topUpCutoff">Pending top-ups requested at or before this time (UTC) count as stuck.</param>
    /// <param name="withdrawalCutoff">Pending withdrawals requested at or before this time (UTC) count as stuck.</param>
    Task<PendingSagaStatistics> ReadAsync(DateTime topUpCutoff, DateTime withdrawalCutoff, CancellationToken cancellationToken);
}

/// <summary>
/// One physical shard's clearing account against the transfers that explain it, for the reconciliation metrics
/// (docs/design/11-postgres-sharding-plan.md, section 4). On every shard, exactly:
/// <c>Balance = SettlingAmount + CompletedAmount − ReceivedAmount</c>: the debit legs of the transfers this shard sends
/// that have not been refunded, less the credit legs it booked for the transfers it receives. Summed over all shards
/// the balance is the money in flight (settling transfers whose credit has not happened yet).
/// </summary>
/// <param name="Balance">The sum of the shard's <c>Clearing</c> ledger lines (minor units).</param>
/// <param name="SettlingAmount">The amount of the shard's transfers in <c>Settling</c>.</param>
/// <param name="CompletedAmount">The amount of the shard's transfers completed through the clearing accounts.</param>
/// <param name="ReceivedAmount">The amount of the shard's credited receipts that came through its clearing account.</param>
/// <param name="Settling">How many of the shard's transfers are settling.</param>
/// <param name="Stuck">Of those, the ones whose debit leg ran at or before the stuck cutoff.</param>
/// <param name="OldestSettlingSince">When the oldest settling transfer's debit leg ran (UTC); null if none.</param>
public sealed record ClearingStatistics(
    long Balance,
    long SettlingAmount,
    long CompletedAmount,
    long ReceivedAmount,
    int Settling,
    int Stuck,
    DateTime? OldestSettlingSince)
{
    /// <summary>What the clearing balance should be from the transfers and receipts.</summary>
    public long Expected => SettlingAmount + CompletedAmount - ReceivedAmount;

    /// <summary>Balance − Expected: zero unless a clearing line was lost, doubled or changed by hand.</summary>
    public long Mismatch => Balance - Expected;
}

/// <summary>Reads <see cref="ClearingStatistics"/> on the scope's shard: aggregate queries over the clearing lines and transfers.</summary>
public interface IClearingReconciliationReader
{
    /// <param name="stuckCutoff">Settling transfers whose debit leg ran at or before this time (UTC) count as stuck.</param>
    Task<ClearingStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken);
}
