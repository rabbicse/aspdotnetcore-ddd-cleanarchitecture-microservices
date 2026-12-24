using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.Abstractions;

/// <summary>
/// The query side (port): everything the GET use cases read, untracked and read-only. It reads the standby when
/// <c>ConnectionStrings:WalletReadConnection</c> is set (the primary otherwise, and for a request whose standby wait
/// timed out), so it may be slightly behind the write side unless the request waited (<c>X-Read-After</c>). Commands
/// never use it: they load and save through the domain's repositories on the primary.
/// </summary>
public interface IWalletReadStore
{
    /// <summary>A wallet with its open holds.</summary>
    Task<WalletAccount?> GetWalletAsync(Guid walletId, CancellationToken cancellationToken);

    /// <summary>The customer's wallet, whatever its status (one per customer).</summary>
    Task<WalletAccount?> GetWalletByCustomerAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>
    /// The live (not <see cref="WalletStatus.Closed"/>) wallet owned by <paramref name="ownerId"/>, or null. Should a
    /// user own more than one (they registered again in KYC), an active one comes first, then the oldest.
    /// </summary>
    Task<WalletAccount?> GetWalletByOwnerAsync(string ownerId, CancellationToken cancellationToken);

    /// <summary>A wallet's ledger entries, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<LedgerEntry>> GetLedgerAsync(Guid walletId, int limit, CancellationToken cancellationToken);

    Task<Transfer?> GetTransferAsync(Guid transferId, CancellationToken cancellationToken);

    /// <summary>
    /// The newest <paramref name="count"/> transfers <paramref name="walletId"/> sent (newest first, then by id). They
    /// are on the sender's shard, which is the wallet's.
    /// </summary>
    Task<IReadOnlyList<Transfer>> GetSentTransfersAsync(Guid walletId, int count, CancellationToken cancellationToken);

    /// <summary>
    /// The receipts of the newest <paramref name="count"/> transfers that reached <paramref name="walletId"/> (credited
    /// or refused, newest decision first, then by id). A receipt is written on the recipient's shard by the credit,
    /// wherever the sender lives (docs/design/11-postgres-sharding-plan.md, section 5), so this is a local read too.
    /// </summary>
    Task<IReadOnlyList<TransferReceipt>> GetReceivedTransfersAsync(Guid walletId, int count, CancellationToken cancellationToken);

    Task<TopUp?> GetTopUpAsync(Guid topUpId, CancellationToken cancellationToken);

    Task<Withdrawal?> GetWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken);

    /// <summary>
    /// The withdrawals from <paramref name="walletId"/>, newest first (then by id), skipping <paramref name="offset"/>
    /// and returning at most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<Withdrawal>> GetWithdrawalsAsync(Guid walletId, int offset, int limit, CancellationToken cancellationToken);
}
