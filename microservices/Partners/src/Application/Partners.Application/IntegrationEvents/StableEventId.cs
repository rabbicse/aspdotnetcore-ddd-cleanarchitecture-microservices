using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Partners.Application.IntegrationEvents;

/// <summary>
/// Event ids derived from what the event is about, not drawn at random (as in Payout): the same answer for the same key
/// always gets the same id. A definitive answer re-sent for a repeated request therefore carries the id of the first
/// send, and the caller's inbox drops the copy.
/// </summary>
public static class StableEventId
{
    /// <summary>A UUID version 8 (RFC 9562, custom) from the first 16 bytes of SHA-256(<paramref name="eventName"/>
    /// ":" <paramref name="subjectId"/>).</summary>
    public static Guid For(string eventName, Guid subjectId) =>
        For(eventName, subjectId.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>The same over a composite subject, for example <c>{payoutId:D}:{attempt}</c>.</summary>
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
