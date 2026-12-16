using System.Globalization;
using System.Net;
using System.Text;
using Notification.Domain.Notifications;

namespace Notification.Application.UseCases.Notifications.Templates;

/// <summary>
/// The message for each <see cref="NotificationTemplate"/>, as plain text and as simple HTML with the same content.
/// Plain C#, no template engine: the messages are short, and the compiler checks every value they use.
/// </summary>
/// <remarks>Every value is HTML-encoded in the HTML body; reason codes come from other services.</remarks>
public static class NotificationTemplates
{
    private const string Greeting = "Hello,";
    private const string Signature = "The Wallet team";
    private const string Footer =
        "This is an automated message from a demo wallet. It was sent to a test address and needs no reply.";

    /// <summary>Renders <paramref name="template"/> with <paramref name="data"/>.</summary>
    /// <exception cref="ArgumentException">The template needs a value that <paramref name="data"/> lacks, or is unknown.</exception>
    public static RenderedMessage Render(NotificationTemplate template, TemplateData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var (subject, paragraphs) = template switch
        {
            NotificationTemplate.Welcome => (
                "Welcome: your wallet is open",
                new[]
                {
                    "Your identity has been verified and your wallet is open.",
                    $"Its currency is {Currency(data)} and its balance is {Money(0, data)}. Top it up to start sending money.",
                }),
            NotificationTemplate.KycRejected => (
                "We could not verify your identity",
                new[]
                {
                    "We could not verify your identity, so we cannot open a wallet for you.",
                    "If you think this is a mistake, please contact support.",
                }),
            NotificationTemplate.ToppedUp => (
                $"You added {Money(Amount(data), data)} to your wallet",
                new[]
                {
                    $"{Money(Amount(data), data)} was added to your wallet.",
                    $"Your balance is now {Money(Require(data.Balance, nameof(data.Balance)), data)}.",
                }),
            NotificationTemplate.TransferSent => (
                $"You sent {Money(Amount(data), data)}",
                new[]
                {
                    $"Your transfer of {Money(Amount(data), data)} was completed.",
                    "The money is in the recipient's wallet.",
                }),
            NotificationTemplate.TransferReceived => (
                $"You received {Money(Amount(data), data)}",
                new[]
                {
                    $"{Money(Amount(data), data)} was transferred to your wallet.",
                }),
            NotificationTemplate.TransferRejected => (
                $"Your transfer of {Money(Amount(data), data)} was not sent",
                new[]
                {
                    $"We could not complete your transfer of {Money(Amount(data), data)}: {TransferReason(data.ReasonCode)}",
                    "The money is back in your available balance.",
                }),
            NotificationTemplate.WithdrawalCompleted => (
                $"Your withdrawal of {Money(Amount(data), data)} was paid out",
                new[]
                {
                    $"Your withdrawal of {Money(Amount(data), data)} was paid out to your bank.",
                    "It may take a little while to show on your bank statement.",
                }),
            NotificationTemplate.WithdrawalFailed => (
                $"Your withdrawal of {Money(Amount(data), data)} failed",
                new[]
                {
                    $"We could not pay out your withdrawal of {Money(Amount(data), data)}: {WithdrawalReason(data.ReasonCode)}",
                    "The money is back in your available balance.",
                }),
            _ => throw new ArgumentException($"Unknown notification template {(int)template}.", nameof(template)),
        };

        var reference = data.Reference is { } id ? $"Reference: {id:D}" : null;
        return new RenderedMessage(subject, Text(paragraphs, reference), Html(subject, paragraphs, reference));
    }

    /// <summary>What a transfer reason code means to the customer (codes from Screening, docs/events.md).</summary>
    public static string TransferReason(string? reasonCode) => reasonCode switch
    {
        "amount-over-limit" => "the amount is over the transfer limit.",
        "recipient-flagged" => "we cannot send money to this recipient.",
        _ => "it did not pass our checks.",
    };

    /// <summary>What a withdrawal reason code means to the customer (codes from Payout, docs/events.md).</summary>
    public static string WithdrawalReason(string? reasonCode) => reasonCode switch
    {
        "bank-declined" => "your bank declined the payment.",
        "attempts-exhausted" => "we could not reach your bank.",
        _ => "the payment did not go through.",
    };

    private static string Text(string[] paragraphs, string? reference)
    {
        var text = new StringBuilder();
        text.Append(Greeting).Append("\n\n");
        foreach (var paragraph in paragraphs)
        {
            text.Append(paragraph).Append("\n\n");
        }

        if (reference is not null)
        {
            text.Append(reference).Append("\n\n");
        }

        text.Append(Signature).Append("\n\n-- \n").Append(Footer).Append('\n');
        return text.ToString();
    }

    private static string Html(string subject, string[] paragraphs, string? reference)
    {
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head><meta charset=\"utf-8\"><title>")
            .Append(Encode(subject))
            .Append("</title></head>\n<body style=\"font-family: Arial, Helvetica, sans-serif; color: #1f2937; line-height: 1.5;\">\n")
            .Append("<h1 style=\"font-size: 20px;\">").Append(Encode(subject)).Append("</h1>\n")
            .Append("<p>").Append(Encode(Greeting)).Append("</p>\n");
        foreach (var paragraph in paragraphs)
        {
            html.Append("<p>").Append(Encode(paragraph)).Append("</p>\n");
        }

        if (reference is not null)
        {
            html.Append("<p style=\"color: #4b5563;\">").Append(Encode(reference)).Append("</p>\n");
        }

        html.Append("<p>").Append(Encode(Signature)).Append("</p>\n")
            .Append("<hr>\n<p style=\"color: #6b7280; font-size: 12px;\">").Append(Encode(Footer)).Append("</p>\n")
            .Append("</body>\n</html>\n");
        return html.ToString();
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static long Amount(TemplateData data) => Require(data.Amount, nameof(data.Amount));

    private static string Currency(TemplateData data) =>
        string.IsNullOrWhiteSpace(data.Currency)
            ? throw new ArgumentException("The template needs the currency.", nameof(data))
            : data.Currency.Trim().ToUpperInvariant();

    private static string Money(long minorUnits, TemplateData data) => MoneyFormatter.Format(minorUnits, Currency(data));

    private static long Require(long? value, string name) =>
        value ?? throw new ArgumentException(
            string.Create(CultureInfo.InvariantCulture, $"The template needs {name}."), nameof(value));
}
