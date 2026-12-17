using System.Net;
using System.Net.Sockets;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MimeKit;
using Notification.Application.Abstractions.Email;
using Notification.Infrastructure.Email;

namespace Notification.Infrastructure.UnitTests;

public class EmailTests
{
    private static readonly EmailMessage Email = new(
        "customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example",
        "You added BDT 500.00 to your wallet",
        "Hello,\n\nBDT 500.00 was added to your wallet.\n",
        "<!DOCTYPE html><html><body><p>BDT 500.00 was added to your wallet.</p></body></html>",
        "notification-0193c1a27f3e7c419d0a5b2e8f1c4a77@wallet.example");

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void The_message_has_a_text_part_then_an_html_part()
    {
        var now = new DateTimeOffset(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);

        using var message = MimeMessageFactory.Create(Email, "Wallet <no-reply@wallet.example>", new FixedTimeProvider(now));

        Assert.Equal(Email.Subject, message.Subject);
        Assert.Equal(now, message.Date);
        Assert.Equal(Email.MessageId, message.MessageId); // stable per notification: every attempt carries the same id
        Assert.Equal("<notification-0193c1a27f3e7c419d0a5b2e8f1c4a77@wallet.example>", message.Headers[HeaderId.MessageId]);
        Assert.Equal("no-reply@wallet.example", Assert.Single(message.From.Mailboxes).Address);
        Assert.Equal("Wallet", message.From.Mailboxes.Single().Name);
        Assert.Equal(Email.To, Assert.Single(message.To.Mailboxes).Address);
        var alternative = Assert.IsType<MultipartAlternative>(message.Body);
        Assert.Collection(alternative,
            text => Assert.Equal("text/plain", text.ContentType.MimeType),
            html => Assert.Equal("text/html", html.ContentType.MimeType));
        // MimeKit may store the body with the platform's line endings.
        Assert.Equal(Email.TextBody, message.TextBody!.ReplaceLineEndings("\n"));
        Assert.Equal(Email.HtmlBody, message.HtmlBody!.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_smtp_settings_bind_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationConnection"] = "Host=unused;Database=unused",
            ["Smtp:Host"] = "message-sandbox",
            ["Smtp:Port"] = "1025",
            ["Smtp:Security"] = "StartTlsWhenAvailable",
            ["Smtp:Timeout"] = "00:00:05",
        }).Build();
        using var provider = new ServiceCollection().AddLogging()
            .AddNotificationInfrastructureServices(configuration)
            .BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<SmtpOptions>>().Value;

        Assert.Equal("message-sandbox", options.Host);
        Assert.Equal(1025, options.Port);
        Assert.Equal(SecureSocketOptions.StartTlsWhenAvailable, options.Security);
        Assert.Equal(TimeSpan.FromSeconds(5), options.Timeout);
        Assert.Equal("Wallet <no-reply@wallet.example>", options.From);
        Assert.IsType<SmtpEmailSender>(provider.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public void Invalid_smtp_settings_are_refused()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationConnection"] = "Host=unused;Database=unused",
            ["Smtp:Port"] = "0",
        }).Build();
        using var provider = new ServiceCollection().AddLogging()
            .AddNotificationInfrastructureServices(configuration)
            .BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<SmtpOptions>>().Value);
    }

    [Fact]
    public async Task A_mail_server_that_is_down_makes_the_send_throw()
    {
        // A port that was free a moment ago: nothing listens there.
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var sender = new SmtpEmailSender(
            Options.Create(new SmtpOptions { Host = "127.0.0.1", Port = port, Timeout = TimeSpan.FromSeconds(5) }),
            TimeProvider.System);

        await Assert.ThrowsAnyAsync<Exception>(() => sender.SendAsync(Email, CancellationToken.None));
    }
}
