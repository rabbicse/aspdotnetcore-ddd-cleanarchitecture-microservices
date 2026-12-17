namespace Wallet.Domain.SeedWork;

/// <summary>
/// The owner of a customer and its wallet: a user id from the identity provider (Chabi's <c>sub</c>), as KYC recorded
/// it and published it in <c>kyc.customer-verified.v1</c>. Compared ordinally; null means "no owner".
/// </summary>
public static class Owner
{
    /// <summary>The longest owner id accepted (KYC's <c>Customer.MaxOwnerIdLength</c>).</summary>
    public const int MaxLength = 200;

    /// <summary>Returns <paramref name="ownerId"/> when it is null or 1 to <see cref="MaxLength"/> non-blank characters.</summary>
    /// <exception cref="DomainException">The owner id is blank or too long.</exception>
    public static string? Validate(string? ownerId)
    {
        if (ownerId is not null && (string.IsNullOrWhiteSpace(ownerId) || ownerId.Length > MaxLength))
        {
            throw new DomainException($"An owner id must be 1 to {MaxLength} characters.");
        }

        return ownerId;
    }

    /// <summary>Whether <paramref name="userId"/> is <paramref name="ownerId"/>. Never true when either is null.</summary>
    public static bool Matches(string? ownerId, string? userId) =>
        ownerId is not null && userId is not null && string.Equals(ownerId, userId, StringComparison.Ordinal);
}
