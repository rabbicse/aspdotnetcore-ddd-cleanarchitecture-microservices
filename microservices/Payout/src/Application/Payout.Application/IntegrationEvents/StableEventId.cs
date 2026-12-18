using System.Security.Cryptography;
using System.Text;

namespace Payout.Application.IntegrationEvents;

/// <summary>
/// Event ids derived from what the event is about, not drawn at random: the same outcome of the same payout always
/// gets the same id. A payout has one final state, so <c>payout.succeeded.v1</c> or <c>payout.failed.v1</c> of one
/// payout id is one event; if it were ever staged again (a re-run after a crash), consumers' inboxes would see the
/// same id and drop the copy.
/// </summary>
public static class StableEventId
{
    /// <summary>A UUID version 8 (RFC 9562, custom) from the first 16 bytes of SHA-256(<paramref name="eventName"/>
    /// ":" <paramref name="subjectId"/>).</summary>
    public static Guid For(string eventName, Guid subjectId) => For(eventName, subjectId.ToString("D"));

    /// <summary>A UUID version 8 from the first 16 bytes of SHA-256(<paramref name="eventName"/> ":"
    /// <paramref name="subject"/>), for a subject that is more than one id (a payout's attempt:
    /// <c>{payoutId:D}:{attempt}</c>).</summary>
    public static Guid For(string eventName, string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{eventName}:{subject}"), hash);

        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 variant
        return new Guid(bytes, bigEndian: true);
    }
}
