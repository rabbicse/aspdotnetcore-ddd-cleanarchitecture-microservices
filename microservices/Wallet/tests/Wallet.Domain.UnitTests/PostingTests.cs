using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.UnitTests;

public class PostingTests
{
    private static readonly DateTime Now = FixedTimeProvider.Default.UtcDateTime;

    public static TheoryData<Posting> Postings() => new()
    {
        Posting.TopUp(Guid.NewGuid(), Guid.NewGuid(), Money.Of(100), Now),
        Posting.Transfer(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Of(250), Now),
        Posting.Withdrawal(Guid.NewGuid(), Guid.NewGuid(), Money.Of(999), Now),
    };

    [Theory]
    [MemberData(nameof(Postings))]
    public void Every_posting_sums_to_zero_and_shares_its_id(Posting posting)
    {
        Assert.Equal(0, posting.Entries.Sum(entry => entry.AmountMinor));
        Assert.All(posting.Entries, entry =>
        {
            Assert.Equal(posting.Id, entry.PostingId);
            Assert.Equal(posting.Kind, entry.Kind);
            Assert.Equal("BDT", entry.Currency);
            Assert.NotEqual(0, entry.AmountMinor);
            Assert.Equal(Now, entry.CreatedOn);
        });
        Assert.Equal(posting.Entries.Count, posting.Entries.Select(entry => entry.Id).Distinct().Count());
    }

    [Fact]
    public void A_transfer_debits_the_sender_and_credits_the_recipient()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();

        var posting = Posting.Transfer(Guid.NewGuid(), sender, recipient, Money.Of(250), Now);

        Assert.Equal(PostingKind.Transfer, posting.Kind);
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.Wallet && e.WalletId == sender && e.AmountMinor == -250);
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.Wallet && e.WalletId == recipient && e.AmountMinor == 250);
    }

    [Fact]
    public void A_transfer_needs_two_wallets()
    {
        var wallet = Guid.NewGuid();

        Assert.Throws<DomainException>(() => Posting.Transfer(Guid.NewGuid(), wallet, wallet, Money.Of(1), Now));
    }

    [Fact]
    public void A_withdrawal_debits_the_wallet_and_credits_the_bank()
    {
        var wallet = Guid.NewGuid();

        var posting = Posting.Withdrawal(Guid.NewGuid(), wallet, Money.Of(999), Now);

        Assert.Equal(PostingKind.Withdrawal, posting.Kind);
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.Wallet && e.WalletId == wallet && e.AmountMinor == -999);
        Assert.Contains(posting.Entries, e => e.Account == LedgerAccount.Bank && e.WalletId is null && e.AmountMinor == 999);
    }

    [Fact]
    public void A_zero_posting_is_refused() =>
        Assert.Throws<DomainException>(() => Posting.TopUp(Guid.NewGuid(), Guid.NewGuid(), Money.Zero, Now));
}
