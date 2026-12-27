using System.Globalization;

namespace Storyline.EndToEndTests;

/// <summary>
/// Wallet's read-your-writes, done as its API asks a client to (microservices/Wallet/docs/api.md, "Reading your own
/// writes"): keep the newest <c>X-Read-After</c> a write answered, per physical shard (a token is
/// <c>&lt;shard&gt;:&lt;lsn&gt;</c>, positions of different shards do not compare), and send them all with every
/// <c>GET</c>, comma separated. With the <c>ha</c> overlay Wallet reads a standby that may be a little behind; with the
/// positions it first waits for each shard's standby (or reads the primary), so a read after this client's write always
/// sees it, whichever shard the write went to.
/// </summary>
public sealed class ReadYourWritesHandler : DelegatingHandler
{
    public const string HeaderName = "X-Read-After";

    private readonly Lock _gate = new();
    private readonly SortedDictionary<string, (ulong Value, string Token)> _newest = new(StringComparer.Ordinal);

    public ReadYourWritesHandler(HttpMessageHandler innerHandler) : base(innerHandler)
    {
    }

    /// <summary>The newest position seen so far per shard, as one header value (null before the first write).</summary>
    public string? Newest
    {
        get
        {
            lock (_gate)
            {
                return _newest.Count == 0 ? null : string.Join(", ", _newest.Values.Select(position => position.Token));
            }
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Method == HttpMethod.Get || request.Method == HttpMethod.Head)
            && !request.Headers.Contains(HeaderName) && Newest is { } positions)
        {
            request.Headers.TryAddWithoutValidation(HeaderName, positions);
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.Headers.TryGetValues(HeaderName, out var values) && values.SingleOrDefault() is { } text)
        {
            Remember(text);
        }

        return response;
    }

    /// <summary>Keeps <paramref name="text"/> if it is a log position past the newest one of its shard.</summary>
    private void Remember(string text)
    {
        if (!TryParseToken(text, out var shard, out var value))
        {
            return;
        }

        lock (_gate)
        {
            if (!_newest.TryGetValue(shard, out var newest) || value > newest.Value)
            {
                _newest[shard] = (value, text);
            }
        }
    }

    /// <summary>A token <c>[&lt;shard&gt;:]&lt;lsn&gt;</c>: its shard ("" for a bare LSN) and its LSN as one number.</summary>
    internal static bool TryParseToken(string text, out string shard, out ulong value)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        shard = colon < 0 ? string.Empty : text[..colon];
        return TryParse(colon < 0 ? text : text[(colon + 1)..], out value)
               && shard.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
    }

    /// <summary>A PostgreSQL LSN (<c>16/B374D848</c>) as one number, so two positions compare.</summary>
    internal static bool TryParse(string text, out ulong value)
    {
        value = 0;
        var parts = text.Split('/');
        if (parts.Length != 2
            || !uint.TryParse(parts[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var high)
            || !uint.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var low))
        {
            return false;
        }

        value = ((ulong)high << 32) | low;
        return true;
    }
}
