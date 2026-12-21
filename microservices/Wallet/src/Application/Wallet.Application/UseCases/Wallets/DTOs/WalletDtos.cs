using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.DTOs;

// The HTTP contract the web and mobile clients build against: amounts are long minor units (poisha) of BDT.

/// <summary>
/// A wallet: <c>GET /api/wallets/{walletId}</c> and <c>GET /api/wallets?customerId=</c>. <see cref="Status"/> is
/// <c>Active</c>, <c>Suspended</c> (KYC sent the customer back to Pending, or rejected them: no new money movement) or
/// <c>Closed</c> (the customer was deleted); <see cref="StatusReason"/> says why (<c>kyc-pending</c>,
/// <c>kyc-rejected</c>, <c>customer-deleted</c>), null while active.
/// </summary>
public sealed record WalletResponse(
    Guid WalletId,
    Guid CustomerId,
    long Balance,
    long AvailableBalance,
    string Currency,
    int Version,
    DateTime OpenedOn,
    string Status,
    string? StatusReason)
{
    public static WalletResponse From(WalletAccount wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        return new WalletResponse(
            wallet.Id, wallet.CustomerId, wallet.Balance.MinorUnits, wallet.AvailableBalance.MinorUnits, wallet.Currency,
            wallet.Version, wallet.OpenedOn, wallet.Status.ToString(), wallet.StatusReason);
    }
}

/// <summary>
/// What <c>GET /api/wallets?customerId=</c> shows a caller who neither owns the wallet nor is an operator: enough to
/// address a transfer to the customer, nothing about the money.
/// </summary>
public sealed record WalletSummaryResponse(Guid WalletId, Guid CustomerId, string Currency)
{
    public static WalletSummaryResponse From(WalletAccount wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        return new WalletSummaryResponse(wallet.Id, wallet.CustomerId, wallet.Currency);
    }
}

/// <summary>
/// The answer to a wallet lookup by customer: <see cref="Wallet"/> when the caller may see the whole wallet (its owner,
/// an operator), otherwise null and only <see cref="Summary"/> is shown.
/// </summary>
public sealed record WalletLookup(WalletResponse? Wallet, WalletSummaryResponse Summary);

/// <summary>One of a wallet's ledger lines: <c>GET /api/wallets/{walletId}/ledger</c>. Amount is signed (credit +, debit −).</summary>
public sealed record LedgerEntryResponse(Guid EntryId, Guid PostingId, string Kind, long Amount, DateTime CreatedOn)
{
    public static LedgerEntryResponse From(LedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new LedgerEntryResponse(entry.Id, entry.PostingId, entry.Kind.ToString(), entry.AmountMinor, entry.CreatedOn);
    }
}
