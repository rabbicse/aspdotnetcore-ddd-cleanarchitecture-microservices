namespace Notification.Application.Abstractions.Email;

/// <summary>One email to one recipient: a plain-text body and an HTML alternative.</summary>
public sealed record EmailMessage(string To, string Subject, string TextBody, string HtmlBody);
