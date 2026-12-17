using MimeKit;
using Notification.Application.Abstractions.Email;

namespace Notification.Infrastructure.Email;

/// <summary>
/// Builds the MIME message: <c>multipart/alternative</c> with the plain-text body first and the HTML body second, and the
/// notification's stable <c>Message-ID</c> (the same on every attempt of one message).
/// </summary>
public static class MimeMessageFactory
{
    public static MimeMessage Create(EmailMessage email, string from, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var body = new BodyBuilder { TextBody = email.TextBody, HtmlBody = email.HtmlBody };
        var message = new MimeMessage
        {
            Subject = email.Subject,
            Date = timeProvider.GetUtcNow(),
            Body = body.ToMessageBody(),
            MessageId = email.MessageId,
        };
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(email.To));
        return message;
    }
}
