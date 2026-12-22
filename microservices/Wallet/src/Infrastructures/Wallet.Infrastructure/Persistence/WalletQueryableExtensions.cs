using Microsoft.EntityFrameworkCore;
using Wallet.Domain.Wallets;

namespace Wallet.Infrastructure.Persistence;

/// <summary>Queries the write repositories and the read store share.</summary>
internal static class WalletQueryableExtensions
{
    /// <summary>Wallets with their open holds (closed ones never change again and do not count).</summary>
    public static IQueryable<WalletAccount> WalletsWithOpenHolds(this DbContext context) =>
        context.Set<WalletAccount>().Include(wallet => wallet.Holds.Where(hold => hold.Status == HoldStatus.Open));
}
