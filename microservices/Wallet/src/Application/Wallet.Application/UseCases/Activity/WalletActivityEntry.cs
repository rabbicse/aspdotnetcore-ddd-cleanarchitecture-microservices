namespace Wallet.Application.UseCases.Activity;

// The activity feed: a CQRS read model of what happened to a wallet, newest first (docs/wallet/README.md, "Activity
// feed"). PostgreSQL stays the source of truth (wallets, ledger, sagas); the feed is a denormalised copy, projected by
// Wallet.Worker from Wallet's own integration events on wallet.events and kept in ScyllaDB. It decides nothing: every
// row restates a fact an event already published, so it holds ids, amounts, reason codes and times only.

/// <summary>What a feed entry records, from the wallet's point of view. Stored as <see cref="WalletActivityKinds.Name"/>.</summary>
public enum WalletActivityKind
{
    /// <summary><c>wallet.opened.v1</c>: the wallet was opened, balance zero.</summary>
    Opened,

    /// <summary><c>wallet.topped-up.v1</c>: a top-up was credited (balance up).</summary>
    ToppedUp,

    /// <summary><c>wallet.top-up-declined.v1</c>: the card gateway declined a top-up; nothing moved.</summary>
    TopUpDeclined,

    /// <summary><c>wallet.transfer-completed.v1</c>, the sender's entry (balance down).</summary>
    TransferSent,

    /// <summary><c>wallet.transfer-completed.v1</c>, the recipient's entry (balance up).</summary>
    TransferReceived,

    /// <summary><c>wallet.transfer-rejected.v1</c>: screening (or the timeout) rejected it; the hold was released.</summary>
    TransferRejected,

    /// <summary><c>wallet.withdrawal-completed.v1</c>: the bank paid out (balance down).</summary>
    WithdrawalCompleted,

    /// <summary><c>wallet.withdrawal-failed.v1</c>: the payout failed; the hold was released.</summary>
    WithdrawalFailed,
}

/// <summary>The wire and storage names of <see cref="WalletActivityKind"/> (kebab case, stable).</summary>
public static class WalletActivityKinds
{
    private static readonly Dictionary<WalletActivityKind, string> Names = new()
    {
        [WalletActivityKind.Opened] = "opened",
        [WalletActivityKind.ToppedUp] = "topped-up",
        [WalletActivityKind.TopUpDeclined] = "top-up-declined",
        [WalletActivityKind.TransferSent] = "transfer-sent",
        [WalletActivityKind.TransferReceived] = "transfer-received",
        [WalletActivityKind.TransferRejected] = "transfer-rejected",
        [WalletActivityKind.WithdrawalCompleted] = "withdrawal-completed",
        [WalletActivityKind.WithdrawalFailed] = "withdrawal-failed",
    };

    private static readonly Dictionary<string, WalletActivityKind> Kinds =
        Names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

    public static string Name(this WalletActivityKind kind) =>
        Names.TryGetValue(kind, out var name) ? name : throw new ArgumentOutOfRangeException(nameof(kind), kind, null);

    public static WalletActivityKind Parse(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Kinds.TryGetValue(name, out var kind)
            ? kind
            : throw new FormatException($"'{name}' is not a wallet activity kind.");
    }
}

/// <summary>
/// One row of a wallet's feed. Its identity is (<see cref="WalletId"/>, <see cref="OccurredAt"/>,
/// <see cref="EventId"/>): the event's id and time, so the same event projected again overwrites the same row (an
/// idempotent upsert, no duplicates). A transfer's one event gives two rows, one per wallet.
/// </summary>
/// <param name="WalletId">The wallet whose feed this is.</param>
/// <param name="EventId">The integration event's id (the outbox row's; a redelivery repeats it).</param>
/// <param name="OccurredAt">The business time (the event's <c>occurred-on</c>), UTC.</param>
/// <param name="Kind">What happened.</param>
/// <param name="ReferenceId">The top-up, transfer or withdrawal id; the wallet id for <see cref="WalletActivityKind.Opened"/>.</param>
/// <param name="CounterpartyWalletId">The other wallet of a transfer; null otherwise.</param>
/// <param name="Amount">The operation's amount in minor units (zero when the wallet was opened).</param>
/// <param name="BalanceChange">The signed effect on the balance: + credited, - debited, 0 when nothing moved.</param>
/// <param name="Currency">ISO 4217 code.</param>
/// <param name="BalanceAfter">The balance after the credit, when the event carries it (top-ups); null otherwise.</param>
/// <param name="ReasonCode">The decline, rejection or failure reason code; null otherwise.</param>
public sealed record WalletActivityEntry(
    Guid WalletId,
    Guid EventId,
    DateTime OccurredAt,
    WalletActivityKind Kind,
    Guid ReferenceId,
    Guid? CounterpartyWalletId,
    long Amount,
    long BalanceChange,
    string Currency,
    long? BalanceAfter,
    string? ReasonCode)
{
    /// <summary>The month bucket of the entry (<see cref="ActivityMonth"/>), part of its partition key.</summary>
    public int Month => ActivityMonth.Of(OccurredAt);
}

/// <summary>
/// The month bucket of a feed row: <c>yyyyMM</c> of its UTC time (202612). A wallet's feed is partitioned by
/// (wallet, month), so one partition never grows past a month of one wallet's activity.
/// </summary>
public static class ActivityMonth
{
    public static int Of(DateTime occurredAt)
    {
        var utc = occurredAt.Kind == DateTimeKind.Local ? occurredAt.ToUniversalTime() : occurredAt;
        return (utc.Year * 100) + utc.Month;
    }

    /// <summary>Whether <paramref name="month"/> looks like a bucket (<c>yyyyMM</c>, month 1 to 12, year 2000 to 9999).</summary>
    public static bool IsValid(int month) => month / 100 is >= 2000 and <= 9999 && month % 100 is >= 1 and <= 12;
}
