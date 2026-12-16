namespace Notification.Application.UseCases.Notifications.Templates;

/// <summary>A rendered template: the subject, a plain-text body and the same content as simple HTML.</summary>
public sealed record RenderedMessage(string Subject, string Text, string Html);
