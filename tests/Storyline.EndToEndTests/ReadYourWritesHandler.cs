using System.Globalization;

namespace Storyline.EndToEndTests;

/// <summary>
/// Wallet's read-your-writes, done as its API asks a client to (microservices/Wallet/docs/api.md, "Reading your own
/// writes"): keep the newest <c>X-Read-After</c> a write answered and send it with every <c>GET</c>. With the <c>ha</c>
/// overlay Wallet reads a standby that may be a little behind; with the position it first waits for the standby (or
/// reads the primary), so a read after this client's write always sees it.
/// </summary>
public sealed class ReadYourWritesHandler : DelegatingHandler
{
    public const string HeaderName = "X-Read-After";

    private readonly Lock _gate = new();
    private ulong _newest;
    private string? _newestText;

    public ReadYourWritesHandler(HttpMessageHandler innerHandler) : base(innerHandler)
    {
    }

    /// <summary>The newest position seen so far (null before the first write).</summary>
    public string? Newest
    {
        get
        {
            lock (_gate)
            {
                return _newestText;
            }
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Method == HttpMethod.Get || request.Method == HttpMethod.Head)
            && !request.Headers.Contains(HeaderName) && Newest is { } position)
        {
            request.Headers.Add(HeaderName, position);
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.Headers.TryGetValues(HeaderName, out var values) && values.SingleOrDefault() is { } text)
        {
            Remember(text);
        }

        return response;
    }

    /// <summary>Keeps <paramref name="text"/> if it is a log position past the newest one.</summary>
    private void Remember(string text)
    {
        if (!TryParse(text, out var value))
        {
            return;
        }

        lock (_gate)
        {
            if (_newestText is null || value > _newest)
            {
                (_newest, _newestText) = (value, text);
            }
        }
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
