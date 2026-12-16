using MailKit;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Options;
using Notification.Application.Abstractions.Email;

namespace Notification.Infrastructure.Email;

/// <summary>
/// Sends email over SMTP with MailKit: one connection per message (connect, optionally authenticate, send, quit).
/// Notifications are few and the consumer handles one event at a time, so pooling would buy nothing.
/// </summary>
/// <remarks>
/// Any failure (connection refused, timeout, a 4xx or 5xx reply) is thrown; the consumer retries the event with backoff,
/// then dead-letters it.
/// </remarks>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options, TimeProvider timeProvider) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var settings = options.Value;

        using var mime = MimeMessageFactory.Create(message, settings.From, timeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);

        using var client = new SmtpClient { Timeout = (int)settings.Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, settings.Security, timeout.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(settings.Username))
            {
                await client.AuthenticateAsync(settings.Username, settings.Password ?? string.Empty, timeout.Token).ConfigureAwait(false);
            }

            await client.SendAsync(new SendRequest(mime), timeout.Token).ConfigureAwait(false);
            await client.DisconnectAsync(quit: true, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The SMTP server did not answer within {settings.Timeout.TotalSeconds:0} s.", exception);
        }
    }
}
