using Wallet.Domain.Ledger;
using Wallet.Domain.Wallets;

namespace Wallet.Application.UseCases.Wallets.DTOs;

// The HTTP contract the web and mobile clients build against: amounts are long minor units (poisha) of BDT.

/// <summary>A wallet: <c>GET /api/wallets/{walletId}</c> and <c>GET /api/wallets?customerId=</c>.</summary>
public sealed record WalletResponse(
    Guid WalletId,
    Guid CustomerId,
    long Balance,
    long AvailableBalance,
    string Currency,
    int Version,
    DateTime OpenedOn)
{
    public static WalletResponse From(WalletAccount wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        return new WalletResponse(
            wallet.Id, wallet.CustomerId, wallet.Balance.MinorUnits, wallet.AvailableBalance.MinorUnits, wallet.Currency,
            wallet.Version, wallet.OpenedOn);
    }
}

/// <summary>One of a wallet's ledger lines: <c>GET /api/wallets/{walletId}/ledger</c>. Amount is signed (credit +, debit −).</summary>
public sealed record LedgerEntryResponse(Guid EntryId, Guid PostingId, string Kind, long Amount, DateTime CreatedOn)
{
    public static LedgerEntryResponse From(LedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new LedgerEntryResponse(entry.Id, entry.PostingId, entry.Kind.ToString(), entry.AmountMinor, entry.CreatedOn);
    }
}

/// <summary>A credited top-up: <c>POST /api/wallets/{walletId}/top-ups</c> (201).</summary>
public sealed record TopUpResponse(
    Guid TopUpId,
    Guid WalletId,
    long Amount,
    string Currency,
    long Balance,
    long AvailableBalance);
