using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UnitTests;

public class NotificationTemplatesTests
{
    private static readonly Guid Reference = Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77");

    // Enough data for every template.
    private static readonly TemplateData Full = new(123450, "BDT", 500000, "amount-over-limit", Reference);

    public static TheoryData<NotificationTemplate> AllTemplates()
    {
        var data = new TheoryData<NotificationTemplate>();
        foreach (var template in Enum.GetValues<NotificationTemplate>())
        {
            data.Add(template);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllTemplates))]
    public void Every_template_renders_a_subject_a_text_and_an_html_body(NotificationTemplate template)
    {
        var message = NotificationTemplates.Render(template, Full);

        Assert.False(string.IsNullOrWhiteSpace(message.Subject));
        Assert.StartsWith("Hello,", message.Text, StringComparison.Ordinal);
        Assert.Contains("The Wallet team", message.Text, StringComparison.Ordinal);
        Assert.StartsWith("<!DOCTYPE html>", message.Html, StringComparison.Ordinal);
        Assert.Contains($"<h1 style=\"font-size: 20px;\">{System.Net.WebUtility.HtmlEncode(message.Subject)}</h1>", message.Html, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', message.Text);
    }

    [Fact]
    public void Welcome_names_the_currency()
    {
        var message = NotificationTemplates.Render(NotificationTemplate.Welcome, new TemplateData(Currency: "BDT"));

        Assert.Equal("Welcome: your wallet is open", message.Subject);
        Assert.Contains("Its currency is BDT and its balance is BDT 0.00.", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Reference:", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejected_needs_no_data_and_gives_no_reason()
    {
        var message = NotificationTemplates.Render(NotificationTemplate.KycRejected, TemplateData.None);

        Assert.Equal("We could not verify your identity", message.Subject);
        Assert.Contains("contact support", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Top_up_shows_the_amount_the_new_balance_and_the_reference()
    {
        var message = NotificationTemplates.Render(
            NotificationTemplate.ToppedUp, new TemplateData(50000, "BDT", Balance: 123450, Reference: Reference));

        Assert.Equal("You added BDT 500.00 to your wallet", message.Subject);
        Assert.Contains("Your balance is now BDT 1,234.50.", message.Text, StringComparison.Ordinal);
        Assert.Contains("Reference: 0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77", message.Text, StringComparison.Ordinal);
        Assert.Contains("<p>Your balance is now BDT 1,234.50.</p>", message.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_completed_transfer_reads_differently_for_the_sender_and_the_recipient()
    {
        var data = new TemplateData(25000, "BDT", Reference: Reference);

        Assert.Equal("You sent BDT 250.00", NotificationTemplates.Render(NotificationTemplate.TransferSent, data).Subject);
        Assert.Equal("You received BDT 250.00", NotificationTemplates.Render(NotificationTemplate.TransferReceived, data).Subject);
    }

    [Theory]
    [InlineData("amount-over-limit", "the amount is over the transfer limit.")]
    [InlineData("recipient-flagged", "we cannot send money to this recipient.")]
    [InlineData("something-new", "it did not pass our checks.")]
    [InlineData(null, "it did not pass our checks.")]
    public void A_rejected_transfer_explains_the_reason_code(string? reasonCode, string explanation)
    {
        var message = NotificationTemplates.Render(
            NotificationTemplate.TransferRejected, new TemplateData(25000, "BDT", ReasonCode: reasonCode));

        Assert.Equal("Your transfer of BDT 250.00 was not sent", message.Subject);
        Assert.Contains($"We could not complete your transfer of BDT 250.00: {explanation}", message.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bank-declined", "your bank declined the payment.")]
    [InlineData("attempts-exhausted", "we could not reach your bank.")]
    [InlineData("other", "the payment did not go through.")]
    public void A_failed_withdrawal_explains_the_reason_code(string reasonCode, string explanation)
    {
        var message = NotificationTemplates.Render(
            NotificationTemplate.WithdrawalFailed, new TemplateData(100000, "BDT", ReasonCode: reasonCode));

        Assert.Equal("Your withdrawal of BDT 1,000.00 failed", message.Subject);
        Assert.Contains(explanation, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_completed_withdrawal_shows_the_amount()
    {
        var message = NotificationTemplates.Render(NotificationTemplate.WithdrawalCompleted, new TemplateData(100000, "BDT"));

        Assert.Equal("Your withdrawal of BDT 1,000.00 was paid out", message.Subject);
    }

    [Fact]
    public void Values_are_html_encoded_in_the_html_body()
    {
        var message = NotificationTemplates.Render(
            NotificationTemplate.ToppedUp, new TemplateData(100, "<b>", Balance: 100));

        Assert.DoesNotContain("<B>", message.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;B&gt; 1.00", message.Html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(NotificationTemplate.ToppedUp)]
    [InlineData(NotificationTemplate.TransferSent)]
    [InlineData(NotificationTemplate.WithdrawalFailed)]
    public void A_money_template_without_an_amount_fails(NotificationTemplate template) =>
        Assert.Throws<ArgumentException>(() => NotificationTemplates.Render(template, new TemplateData(Currency: "BDT", Balance: 1)));

    [Fact]
    public void A_top_up_without_the_balance_fails() =>
        Assert.Throws<ArgumentException>(() =>
            NotificationTemplates.Render(NotificationTemplate.ToppedUp, new TemplateData(100, "BDT")));

    [Fact]
    public void Welcome_without_a_currency_fails() =>
        Assert.Throws<ArgumentException>(() => NotificationTemplates.Render(NotificationTemplate.Welcome, TemplateData.None));

    [Fact]
    public void An_unknown_template_fails() =>
        Assert.Throws<ArgumentException>(() => NotificationTemplates.Render((NotificationTemplate)99, Full));
}
