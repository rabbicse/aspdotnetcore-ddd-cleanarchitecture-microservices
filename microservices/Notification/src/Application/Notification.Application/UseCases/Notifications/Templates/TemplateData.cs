namespace Notification.Application.UseCases.Notifications.Templates;

/// <summary>
/// The values a template shows, taken from the event. Ids, amounts and codes only: events carry no personal data.
/// </summary>
/// <param name="Amount">Minor units (poisha for BDT).</param>
/// <param name="Currency">ISO 4217 code (BDT).</param>
/// <param name="Balance">The balance after a top-up, in minor units.</param>
/// <param name="ReasonCode">Why something failed (<c>amount-over-limit</c>, <c>recipient-flagged</c>, <c>bank-declined</c>, <c>attempts-exhausted</c>).</param>
/// <param name="Reference">The id of the top-up, transfer or withdrawal, shown so the customer can quote it.</param>
public sealed record TemplateData(
    long? Amount = null,
    string? Currency = null,
    long? Balance = null,
    string? ReasonCode = null,
    Guid? Reference = null)
{
    public static TemplateData None { get; } = new();
}
