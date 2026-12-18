namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>The names of KYC's streams.</summary>
public static class CustomerStreams
{
    /// <summary>The prefix of every customer stream; the publisher subscribes to the streams that start with it.</summary>
    public const string CustomerPrefix = "customer-";

    /// <summary>
    /// The prefix of the owner reservations. No hyphen after "customer": the category of <c>customer-owner-x</c> would be
    /// <c>customer</c>, and the reservations must not mix with the customer streams (nor match <see cref="CustomerPrefix"/>).
    /// </summary>
    public const string OwnerPrefix = "customerowner-";

    /// <summary><c>customer-{id}</c>: the customer's events.</summary>
    public static string Customer(Guid customerId) => CustomerPrefix + customerId.ToString("D");

    /// <summary><c>customerowner-{ownerId}</c>: who holds the owner's one live customer.</summary>
    public static string Owner(string ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return OwnerPrefix + ownerId;
    }

    /// <summary>The customer id of a customer stream, or null for another stream.</summary>
    public static Guid? CustomerIdOf(string stream) =>
        stream.StartsWith(CustomerPrefix, StringComparison.Ordinal)
        && Guid.TryParse(stream.AsSpan(CustomerPrefix.Length), out var id)
            ? id
            : null;
}
