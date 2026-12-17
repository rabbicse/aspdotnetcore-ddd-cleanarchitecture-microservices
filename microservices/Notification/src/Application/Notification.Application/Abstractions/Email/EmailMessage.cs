namespace Notification.Application.Abstractions.Email;

/// <summary>One email to one recipient: a plain-text body and an HTML alternative.</summary>
/// <param name="MessageId">
/// The <c>Message-ID</c> header (without angle brackets). Stable per notification, so every attempt of one message
/// carries the same id and a deduplicating server or client can drop a resend.
/// </param>
public sealed record EmailMessage(string To, string Subject, string TextBody, string HtmlBody, string MessageId);
