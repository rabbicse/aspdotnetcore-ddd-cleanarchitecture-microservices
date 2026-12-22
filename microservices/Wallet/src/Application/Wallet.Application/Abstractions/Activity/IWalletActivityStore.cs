using Wallet.Application.UseCases.Activity;

namespace Wallet.Application.Abstractions.Activity;

/// <summary>
/// The activity feed's store (port; ScyllaDB in Wallet.Infrastructure, <c>WalletActivity:*</c>). Writes are idempotent
/// upserts keyed by the entry's identity, so a redelivered event never duplicates a row and the projection needs no
/// inbox. Transient failures (no replica reachable, a timeout) throw
/// <see cref="WalletActivityStoreUnavailableException"/>.
/// </summary>
public interface IWalletActivityStore
{
    /// <summary>False when the feed is turned off (<c>WalletActivity:Enabled=false</c>, the default): nothing is stored or read.</summary>
    bool IsEnabled { get; }

    /// <summary>Upserts the entries (each into its wallet's month partition).</summary>
    Task AppendAsync(IReadOnlyList<WalletActivityEntry> entries, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> entries of <paramref name="walletId"/>, newest first, from
    /// <paramref name="from"/> (null: the newest). <see cref="WalletActivityPage.Next"/> is where the next page starts,
    /// or null at the end of the feed.
    /// </summary>
    /// <exception cref="InvalidActivityCursorException">The store rejected <paramref name="from"/>'s cursor.</exception>
    Task<WalletActivityPage> ReadAsync(
        Guid walletId, int limit, WalletActivityPosition? from, CancellationToken cancellationToken);
}

/// <summary>
/// Where a page starts: a month bucket (<see cref="ActivityMonth"/>) and, inside it, the store's own opaque cursor
/// (null: the newest row of that month).
/// </summary>
public sealed record WalletActivityPosition(int Month, byte[]? Cursor);

/// <summary>A page of a wallet's feed, newest first, and where the next one starts (null: the end).</summary>
public sealed record WalletActivityPage(IReadOnlyList<WalletActivityEntry> Entries, WalletActivityPosition? Next);

/// <summary>The activity store could not be reached or answered too late; the request can be tried again.</summary>
public sealed class WalletActivityStoreUnavailableException : Exception
{
    public WalletActivityStoreUnavailableException() { }

    public WalletActivityStoreUnavailableException(string message) : base(message) { }

    public WalletActivityStoreUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The store rejected a page cursor (tampered with, or from another query).</summary>
public sealed class InvalidActivityCursorException : Exception
{
    public InvalidActivityCursorException() { }

    public InvalidActivityCursorException(string message) : base(message) { }

    public InvalidActivityCursorException(string message, Exception innerException) : base(message, innerException) { }
}
