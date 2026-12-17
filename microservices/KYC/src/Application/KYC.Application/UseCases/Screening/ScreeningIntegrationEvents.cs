using Mehedi.EventBus;

namespace KYC.Application.UseCases.Screening;

// The Screening service's customer results, as KYC reads them from topic "screening.results" (docs/events.md).
// KYC declares its own records with the contract's wire names and fields; it shares no code with Screening.
// The transfer results on the same topic (screening.transfer-*.v1) are for Wallet: KYC does not know their names, so
// its consumer skips them.

/// <summary>The topics KYC reads that another service publishes.</summary>
public static class ScreeningTopics
{
    /// <summary>Screening's results, keyed by customer id (customer results) or transfer id (transfer results).</summary>
    public const string Results = "screening.results";
}

/// <summary>A customer's name matched nothing on the sanctions list.</summary>
/// <param name="ScreeningId">Screening's id for the check.</param>
/// <param name="CustomerId">The customer that was screened.</param>
[EventName("screening.customer-cleared.v1")]
public sealed record CustomerClearedIntegrationEvent(Guid ScreeningId, Guid CustomerId) : IntegrationEvent;

/// <summary>A customer's name matched the sanctions list. Carries a reason code, never the matched entry or name.</summary>
/// <param name="ScreeningId">Screening's id for the check.</param>
/// <param name="CustomerId">The customer that was screened.</param>
/// <param name="ReasonCode">Why it was flagged, for example <c>sanctions-match</c>.</param>
[EventName("screening.customer-flagged.v1")]
public sealed record CustomerFlaggedIntegrationEvent(Guid ScreeningId, Guid CustomerId, string ReasonCode) : IntegrationEvent;

/// <summary>Turns a screening reason code into the rejection reason KYC stores on the customer.</summary>
public static class ScreeningReasons
{
    /// <summary>The reason code for a name on the sanctions list.</summary>
    public const string SanctionsMatch = "sanctions-match";

    /// <summary>The longest reason code quoted in a rejection reason; longer codes are cut.</summary>
    public const int MaxQuotedCodeLength = 100;

    /// <summary>
    /// The rejection reason for <paramref name="reasonCode"/>: a sentence for the codes KYC knows, the code itself for
    /// any other (a reason code is never personal data).
    /// </summary>
    public static string ToRejectionReason(string? reasonCode)
    {
        var code = reasonCode?.Trim() ?? string.Empty;
        if (string.Equals(code, SanctionsMatch, StringComparison.OrdinalIgnoreCase))
        {
            return "Failed sanctions screening";
        }

        if (code.Length == 0)
        {
            return "Failed screening";
        }

        return $"Failed screening ({(code.Length > MaxQuotedCodeLength ? code[..MaxQuotedCodeLength] : code)})";
    }
}
