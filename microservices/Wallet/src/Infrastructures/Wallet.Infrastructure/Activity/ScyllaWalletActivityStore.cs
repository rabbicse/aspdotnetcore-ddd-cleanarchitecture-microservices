using Cassandra;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.UseCases.Activity;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// The activity feed on ScyllaDB (<see cref="WalletActivitySchema"/>). Writes: per entry, the month marker, then the row,
/// two idempotent upserts (no batch: they are different partitions, and a logged batch would buy nothing a retry does
/// not). Reads: the wallet's months newest first, then each month's partition with the driver's manual paging until
/// the page is full; the next position is (month, the driver's paging state) or the next older month.
/// </summary>
public sealed class ScyllaWalletActivityStore(ScyllaSession scylla, WalletActivityMetrics metrics) : IWalletActivityStore
{
    public bool IsEnabled => true;

    public async Task AppendAsync(IReadOnlyList<WalletActivityEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await Run(async () =>
        {
            var statements = await scylla.GetAsync(cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                await statements.Session.ExecuteAsync(statements.InsertMonth.Bind(entry.WalletId, entry.Month))
                    .ConfigureAwait(false);
                await statements.Session.ExecuteAsync(statements.InsertEntry.Bind(
                        entry.WalletId,
                        entry.Month,
                        new DateTimeOffset(DateTime.SpecifyKind(entry.OccurredAt, DateTimeKind.Utc)),
                        entry.EventId,
                        entry.Kind.Name(),
                        entry.ReferenceId,
                        // Unset, not null, for absent values: a null would write a tombstone.
                        entry.CounterpartyWalletId is { } counterparty ? counterparty : (object)Unset.Value,
                        entry.Amount,
                        entry.BalanceChange,
                        entry.Currency,
                        entry.BalanceAfter is { } balance ? balance : (object)Unset.Value,
                        entry.ReasonCode ?? (object)Unset.Value))
                    .ConfigureAwait(false);
            }

            return 0;
        }, cursorGiven: false).ConfigureAwait(false);
        metrics.Written(entries.Count);
    }

    public Task<WalletActivityPage> ReadAsync(
        Guid walletId, int limit, WalletActivityPosition? from, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return Run(async () =>
        {
            var statements = await scylla.GetAsync(cancellationToken).ConfigureAwait(false);
            var monthRows = await statements.Session.ExecuteAsync(statements.SelectMonths.Bind(walletId)).ConfigureAwait(false);
            var months = monthRows.Select(row => row.GetValue<int>("month"))
                .Where(month => from is null || month <= from.Month)
                .ToList(); // newest first (clustering order)

            var entries = new List<WalletActivityEntry>(limit);
            for (var i = 0; i < months.Count; i++)
            {
                var month = months[i];
                var pagingState = from is not null && month == from.Month ? from.Cursor : null;
                do
                {
                    var statement = statements.SelectPage.Bind(walletId, month)
                        .SetPageSize(limit - entries.Count)
                        .SetAutoPage(false)
                        .SetPagingState(pagingState);
                    var rows = await statements.Session.ExecuteAsync(statement).ConfigureAwait(false);
                    entries.AddRange(rows.Select(row => Read(walletId, row)));
                    pagingState = rows.PagingState;
                }
                // Scylla may end a page early (size limits) and still hand back a paging state: keep reading the month.
                while (entries.Count < limit && pagingState is not null);

                if (entries.Count >= limit)
                {
                    WalletActivityPosition? next = pagingState is not null ? new(month, pagingState)
                        : i + 1 < months.Count ? new(months[i + 1], null)
                        : null;
                    return new WalletActivityPage(entries, next);
                }
            }

            return new WalletActivityPage(entries, null);
        }, cursorGiven: from?.Cursor is not null);
    }

    private static WalletActivityEntry Read(Guid walletId, Row row) => new(
        walletId,
        row.GetValue<Guid>("event_id"),
        row.GetValue<DateTimeOffset>("occurred_at").UtcDateTime,
        WalletActivityKinds.Parse(row.GetValue<string>("kind")),
        row.GetValue<Guid>("reference_id"),
        row.GetValue<Guid?>("counterparty_wallet_id"),
        row.GetValue<long>("amount"),
        row.GetValue<long>("balance_change"),
        row.GetValue<string>("currency"),
        row.GetValue<long?>("balance_after"),
        row.GetValue<string?>("reason_code"));

    // Transient driver failures become WalletActivityStoreUnavailableException (the API answers 503, the projection
    // waits and tries again); a cursor the server refuses becomes InvalidActivityCursorException (400).
    private async Task<T> Run<T>(Func<Task<T>> operation, bool cursorGiven)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (WalletActivityStoreUnavailableException)
        {
            metrics.Unavailable();
            throw;
        }
        catch (Exception exception) when (IsTransient(exception))
        {
            metrics.Unavailable();
            throw new WalletActivityStoreUnavailableException(
                $"ScyllaDB did not answer: {exception.GetType().Name}.", exception);
        }
        // The server answers a paging state it cannot read with a protocol error (or an invalid request): with a cursor
        // given, a non-transient driver error is the cursor's.
        catch (Exception exception) when (cursorGiven && exception is DriverException or ArgumentException)
        {
            throw new InvalidActivityCursorException("The store rejected the page cursor.", exception);
        }
    }

    internal static bool IsTransient(Exception exception) => exception is NoHostAvailableException
        or OperationTimedOutException or UnavailableException or QueryTimeoutException or ReadFailureException
        or WriteFailureException or BusyPoolException;
}
