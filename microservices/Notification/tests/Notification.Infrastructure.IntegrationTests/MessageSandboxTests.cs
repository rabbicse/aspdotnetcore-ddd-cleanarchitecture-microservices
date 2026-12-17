using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using Notification.Application.Abstractions.Email;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;
using Notification.Infrastructure.Email;

namespace Notification.Infrastructure.IntegrationTests;

/// <summary>A [Fact] that runs only when a message sandbox (tools/message-sandbox) is reachable; skipped otherwise.</summary>
public sealed class SandboxFactAttribute : FactAttribute
{
    /// <summary>The sandbox's HTTP API, for example <c>http://localhost:18099</c> (the compose "notification" overlay).</summary>
    public const string UrlVariable = "NOTIFICATION_TEST_SANDBOX_URL";

    /// <summary>The sandbox's SMTP endpoint as <c>host:port</c>, for example <c>localhost:11025</c>.</summary>
    public const string SmtpVariable = "NOTIFICATION_TEST_SANDBOX_SMTP";

    public SandboxFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UrlVariable)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SmtpVariable)))
        {
            Skip = $"Set {UrlVariable} and {SmtpVariable} to send through a running message sandbox.";
        }
    }
}

/// <summary>
/// MailKit against the repository's own message sandbox: what Notification sends is what the web and mobile clients
/// will read back from <c>GET /api/messages?to=</c>.
/// </summary>
[Trait("Category", "Integration")]
public sealed class MessageSandboxTests
{
    private sealed record SandboxMessage(string Id, string Channel, string From, IReadOnlyList<string> To, string Subject, string Text, string Html, DateTimeOffset ReceivedOn);

    private sealed record SandboxPage(IReadOnlyList<SandboxMessage> Items);

    [SandboxFact]
    public async Task A_rendered_notification_arrives_in_the_sandbox_with_its_text_and_html()
    {
        var smtp = Environment.GetEnvironmentVariable(SandboxFactAttribute.SmtpVariable)!.Split(':');
        var sender = new SmtpEmailSender(
            Options.Create(new SmtpOptions { Host = smtp[0], Port = int.Parse(smtp[1], System.Globalization.CultureInfo.InvariantCulture) }),
            TimeProvider.System);
        var customerId = Guid.NewGuid();
        var to = CustomerNotification.EmailAddressFor(customerId);
        var content = NotificationTemplates.Render(
            NotificationTemplate.TransferRejected, new TemplateData(900000, "BDT", ReasonCode: "amount-over-limit", Reference: Guid.NewGuid()));

        await sender.SendAsync(new EmailMessage(to, content.Subject, content.Text, content.Html, $"notification-{Guid.NewGuid():N}@wallet.example"), CancellationToken.None);

        using var http = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable(SandboxFactAttribute.UrlVariable)!) };
        var page = await http.GetFromJsonAsync<SandboxPage>($"/api/messages?to={Uri.EscapeDataString(to)}&channel=email");
        var message = Assert.Single(page!.Items);
        Assert.Equal("email", message.Channel);
        Assert.Equal([to], message.To);
        Assert.Equal("Your transfer of BDT 9,000.00 was not sent", message.Subject);
        Assert.Contains("the amount is over the transfer limit.", message.Text, StringComparison.Ordinal);
        Assert.Contains("<h1 style=\"font-size: 20px;\">Your transfer of BDT 9,000.00 was not sent</h1>", message.Html, StringComparison.Ordinal);
        Assert.Contains("no-reply@wallet.example", message.From, StringComparison.Ordinal);
    }
}
