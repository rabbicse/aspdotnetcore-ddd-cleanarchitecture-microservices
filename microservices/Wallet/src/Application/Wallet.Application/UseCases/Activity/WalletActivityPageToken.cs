using System.Buffers.Binary;
using Wallet.Application.Abstractions.Activity;

namespace Wallet.Application.UseCases.Activity;

/// <summary>
/// The opaque <c>pageState</c> of <c>GET /api/wallets/{walletId}/activity</c>: base64url of a version byte, the wallet
/// id, the month bucket and the store's cursor inside it. It names its wallet, so a token is only accepted for the
/// wallet it was issued for (anything else is 400). Clients must not parse it; its layout may change with the version.
/// </summary>
public static class WalletActivityPageToken
{
    /// <summary>The longest token accepted (characters), far above a real one (a Scylla paging state is tens of bytes).</summary>
    public const int MaxLength = 2048;

    private const byte Version = 1;
    private const int HeaderLength = 1 + 16 + 4;

    public static string Encode(Guid walletId, WalletActivityPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        var cursor = position.Cursor ?? [];
        var bytes = new byte[HeaderLength + cursor.Length];
        bytes[0] = Version;
        walletId.TryWriteBytes(bytes.AsSpan(1, 16));
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(17, 4), position.Month);
        cursor.CopyTo(bytes.AsSpan(HeaderLength));
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Whether <paramref name="token"/> is well formed (the wallet is checked by <see cref="TryDecode"/>).</summary>
    public static bool IsWellFormed(string? token) => TryRead(token, out _, out _);

    /// <summary>Reads a token issued for <paramref name="walletId"/>; false when it is malformed or for another wallet.</summary>
    public static bool TryDecode(string? token, Guid walletId, out WalletActivityPosition? position)
    {
        position = null;
        if (!TryRead(token, out var issuedFor, out var read) || issuedFor != walletId)
        {
            return false;
        }

        position = read;
        return true;
    }

    private static bool TryRead(string? token, out Guid walletId, out WalletActivityPosition? position)
    {
        walletId = Guid.Empty;
        position = null;
        if (string.IsNullOrEmpty(token) || token.Length > MaxLength)
        {
            return false;
        }

        var base64 = token.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        var bytes = new byte[base64.Length];
        if (!Convert.TryFromBase64String(base64, bytes, out var length) || length < HeaderLength || bytes[0] != Version)
        {
            return false;
        }

        var month = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(17, 4));
        if (!ActivityMonth.IsValid(month))
        {
            return false;
        }

        walletId = new Guid(bytes.AsSpan(1, 16));
        var cursor = length == HeaderLength ? null : bytes.AsSpan(HeaderLength, length - HeaderLength).ToArray();
        position = new WalletActivityPosition(month, cursor);
        return true;
    }
}
