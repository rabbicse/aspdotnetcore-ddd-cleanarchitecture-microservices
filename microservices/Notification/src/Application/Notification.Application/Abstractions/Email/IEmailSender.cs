namespace Notification.Application.Abstractions.Email;

/// <summary>Sends an email (SMTP in Notification.Infrastructure; the message sandbox in compose).</summary>
public interface IEmailSender
{
    /// <summary>Returns once the mail server accepted the message; throws if it did not.</summary>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
