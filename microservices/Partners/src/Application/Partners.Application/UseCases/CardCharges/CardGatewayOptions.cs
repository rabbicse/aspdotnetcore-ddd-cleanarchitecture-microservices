namespace Partners.Application.UseCases.CardCharges;

/// <summary>
/// The fake card gateway (<c>Partners:CardGateway</c>). It approves every charge by default, like the in-process fake
/// Wallet had before; <see cref="DeclineRate"/> makes it decline a share of the new charges (<c>card-declined</c>).
/// </summary>
public sealed class CardGatewayOptions
{
    public const string SectionName = "Partners:CardGateway";

    /// <summary>The share of new charges that are declined, 0 to 1. Default 0 (every charge is approved).</summary>
    public double DeclineRate { get; set; }

    /// <summary>A seed for the random declines, for a reproducible run; none means a different run each time.</summary>
    public int? Seed { get; set; }
}
