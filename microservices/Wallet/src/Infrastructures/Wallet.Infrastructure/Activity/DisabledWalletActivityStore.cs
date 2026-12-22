using Wallet.Application.Abstractions.Activity;

namespace Wallet.Infrastructure.Activity;

/// <summary>The feed when <c>WalletActivity:Enabled=false</c>: the use cases see <see cref="IsEnabled"/> false and answer 503.</summary>
public sealed class DisabledWalletActivityStore : IWalletActivityStore
{
    public bool IsEnabled => false;

    public Task AppendAsync(IReadOnlyList<Application.UseCases.Activity.WalletActivityEntry> entries, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The activity feed is turned off (WalletActivity:Enabled=false).");

    public Task<WalletActivityPage> ReadAsync(
        Guid walletId, int limit, WalletActivityPosition? from, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The activity feed is turned off (WalletActivity:Enabled=false).");
}
