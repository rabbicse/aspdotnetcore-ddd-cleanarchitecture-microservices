namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>Where a request's queries read.</summary>
public enum ReadSource
{
    /// <summary>The read connection: the standby when one is configured (else the primary).</summary>
    Replica,

    /// <summary>The write connection, because the standby had not replayed the request's position in time.</summary>
    Primary,
}

/// <summary>
/// The current request's <see cref="ReadSource"/> (scoped). <see cref="ReadAfterWriteRouter"/> sets it before the
/// handler runs; <see cref="WalletReadStore"/> reads it at its first query.
/// </summary>
public sealed class ReadRoute
{
    public ReadSource Source { get; private set; } = ReadSource.Replica;

    public void ReadFromPrimary() => Source = ReadSource.Primary;
}

/// <summary>
/// The read connection (<c>ConnectionStrings:WalletReadConnection</c>), if any. Without one, queries read the write
/// connection and there is nothing to wait for.
/// </summary>
public sealed class ReadReplica(string? connectionString)
{
    public string? ConnectionString { get; } = string.IsNullOrWhiteSpace(connectionString) ? null : connectionString;

    public bool IsConfigured => ConnectionString is not null;
}
