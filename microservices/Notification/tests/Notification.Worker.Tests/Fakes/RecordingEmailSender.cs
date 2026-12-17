using System.Collections.Concurrent;
using Notification.Application.Abstractions.Email;

namespace Notification.Worker.Tests.Fakes;

/// <summary>Stands in for the SMTP sender: records what would be sent, and fails for the recipients it is told to.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();
    private readonly ConcurrentDictionary<string, int> _failuresLeft = new(StringComparer.Ordinal);

    public IReadOnlyList<EmailMessage> Sent => [.. _sent];

    /// <summary>The next <paramref name="times"/> sends to <paramref name="to"/> fail like an unreachable server.</summary>
    public void FailFor(string to, int times = 1) => _failuresLeft[to] = times;

    public IReadOnlyList<EmailMessage> SentTo(string to) => [.. _sent.Where(message => message.To == to)];

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_failuresLeft.TryGetValue(message.To, out var left) && left > 0)
        {
            _failuresLeft[message.To] = left - 1;
            throw new IOException("The mail server is not reachable (test).");
        }

        _sent.Enqueue(message);
        return Task.CompletedTask;
    }
}
