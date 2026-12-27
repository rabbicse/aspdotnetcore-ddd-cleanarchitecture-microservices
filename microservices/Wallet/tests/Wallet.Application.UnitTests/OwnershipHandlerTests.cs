using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.TopUps.Queries;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Transfers.Queries;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Application.UseCases.Withdrawals.Queries;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UnitTests;

/// <summary>
/// Who may do what with a wallet (docs/api.md, "Auth"): its owner (the token's <c>sub</c> KYC recorded), operators
/// (<c>wallet:read</c> reads everything, <c>wallet:operate</c> also moves money), and the service itself. Everyone else
/// is forbidden, and a forbidden command changes nothing.
/// </summary>
public class OwnershipHandlerTests
{
    private const string Alice = "user-alice";
    private const string Bob = "user-bob";
    private const string Mallory = "user-mallory";

    private readonly Ports _ports = new();

    private WalletQueryHandlers Queries() => new(_ports.Reads, _ports.Caller, new ReadStoreWalletOwnerLookup(_ports.Reads));

    private TopUpWalletCommandHandler TopUp() => new(
        _ports.Wallets, _ports.TopUps, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<TopUpWalletCommandHandler>());

    private RequestTransferCommandHandler Transfer() => new(
        _ports.Wallets, _ports.Directory, _ports.Transfers, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<RequestTransferCommandHandler>());

    private RequestWithdrawalCommandHandler Withdraw() => new(
        _ports.Wallets, _ports.Withdrawals, _ports.Idempotency, _ports.UnitOfWork, _ports.Clock,
        _ports.Caller, _ports.Options, Ports.Log<RequestWithdrawalCommandHandler>());

    private GetTransferQueryHandler GetTransfer() => new(_ports.Reads, _ports.Caller);

    private GetTopUpQueryHandler GetTopUp() => new(_ports.Reads, _ports.Caller);

    private GetWithdrawalQueryHandler GetWithdrawal() => new(_ports.Reads, _ports.Caller);

    // ---- reading a wallet ------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_reads_their_wallet_and_its_ledger()
    {
        var wallet = _ports.Wallet(1_000, Alice);
        _ports.Caller.Customer(Alice);

        var byId = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);
        var ledger = await Queries().Handle(new GetLedgerQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, byId.Status);
        Assert.Equal(ResultStatus.Ok, ledger.Status);
    }

    [Fact]
    public async Task Another_customer_is_forbidden_the_wallet_and_its_ledger()
    {
        var wallet = _ports.Wallet(1_000, Alice);
        _ports.Caller.Customer(Mallory);

        var byId = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);
        var ledger = await Queries().Handle(new GetLedgerQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, byId.Status);
        Assert.Equal(ResultStatus.Forbidden, ledger.Status);
        await _ports.Reads.DidNotReceiveWithAnyArgs().GetLedgerAsync(default, default, default);
    }

    [Fact]
    public async Task An_unowned_wallet_is_for_operators_only()
    {
        var wallet = _ports.Wallet(1_000, ownerId: null);

        _ports.Caller.Customer(Alice);
        var customer = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);
        _ports.Caller.Reader(Bob);
        var reader = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, customer.Status);
        Assert.Equal(ResultStatus.Ok, reader.Status);
    }

    [Fact]
    public async Task An_unknown_wallet_is_still_404()
    {
        _ports.Caller.Customer(Mallory);

        var result = await Queries().Handle(new GetWalletQuery(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task Looking_up_someone_elses_wallet_by_customer_shows_only_the_summary()
    {
        var wallet = _ports.Wallet(1_000, Alice);

        _ports.Caller.Customer(Mallory);
        var stranger = await Queries().Handle(new GetWalletByCustomerQuery(wallet.CustomerId), CancellationToken.None);
        _ports.Caller.Customer(Alice);
        var owner = await Queries().Handle(new GetWalletByCustomerQuery(wallet.CustomerId), CancellationToken.None);
        _ports.Caller.Reader(Bob);
        var reader = await Queries().Handle(new GetWalletByCustomerQuery(wallet.CustomerId), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, stranger.Status);
        Assert.Null(stranger.Value.Wallet);
        Assert.Equal(wallet.Id, stranger.Value.Summary.WalletId);
        Assert.Equal(wallet.CustomerId, stranger.Value.Summary.CustomerId);
        Assert.Equal("BDT", stranger.Value.Summary.Currency);
        Assert.Equal(1_000, owner.Value.Wallet?.Balance);
        Assert.Equal(1_000, reader.Value.Wallet?.Balance);
    }

    [Fact]
    public async Task My_wallet_is_the_one_i_own()
    {
        var wallet = _ports.Wallet(ownerId: Alice);
        _ports.Reads.GetWalletByOwnerAsync(Alice, Arg.Any<CancellationToken>()).Returns(wallet);

        _ports.Caller.Customer(Alice);
        var mine = await Queries().Handle(new GetMyWalletQuery(), CancellationToken.None);
        _ports.Caller.Customer(Bob);
        var none = await Queries().Handle(new GetMyWalletQuery(), CancellationToken.None);

        Assert.Equal(wallet.Id, mine.Value.WalletId);
        Assert.Equal(ResultStatus.NotFound, none.Status);
    }

    [Fact]
    public async Task Without_a_user_there_is_no_my_wallet()
    {
        var result = await Queries().Handle(new GetMyWalletQuery(), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        await _ports.Reads.DidNotReceiveWithAnyArgs().GetWalletByOwnerAsync(default!, default);
    }

    // ---- moving money ----------------------------------------------------------------------------

    [Fact]
    public async Task Only_the_owner_or_a_wallet_operator_moves_money()
    {
        var wallet = _ports.Wallet(10_000, Alice);
        var recipient = _ports.Wallet(ownerId: Bob);

        _ports.Caller.Reader(Mallory);
        var topUpByReader = await TopUp().Handle(new TopUpWalletCommand(wallet.Id, 100, "k1"), CancellationToken.None);
        var transferByReader = await Transfer().Handle(
            new RequestTransferCommand(wallet.Id, recipient.Id, 100, "k1"), CancellationToken.None);
        var withdrawalByReader = await Withdraw().Handle(
            new RequestWithdrawalCommand(wallet.Id, 100, "bank-ref", "k1"), CancellationToken.None);

        _ports.Caller.Operator(Mallory);
        var topUpByOperator = await TopUp().Handle(new TopUpWalletCommand(wallet.Id, 100, "k2"), CancellationToken.None);

        _ports.Caller.Customer(Alice);
        var transferByOwner = await Transfer().Handle(
            new RequestTransferCommand(wallet.Id, recipient.Id, 100, "k3"), CancellationToken.None);
        var withdrawalByOwner = await Withdraw().Handle(
            new RequestWithdrawalCommand(wallet.Id, 100, "bank-ref", "k3"), CancellationToken.None);

        Assert.All([topUpByReader.Status, transferByReader.Status, withdrawalByReader.Status],
            status => Assert.Equal(ResultStatus.Forbidden, status));
        Assert.All([topUpByOperator.Status, transferByOwner.Status, withdrawalByOwner.Status],
            status => Assert.Equal(ResultStatus.Ok, status));
    }

    [Fact]
    public async Task A_forbidden_command_changes_nothing_and_never_replays_the_owners_answer()
    {
        var wallet = _ports.Wallet(10_000, Alice);
        var recipient = _ports.Wallet(ownerId: Bob);
        _ports.Caller.Customer(Alice);
        await TopUp().Handle(new TopUpWalletCommand(wallet.Id, 500, "same-key"), CancellationToken.None);
        _ports.Idempotency.Commit();
        _ports.UnitOfWork.ClearReceivedCalls();

        _ports.Caller.Customer(Mallory);
        var topUp = await TopUp().Handle(new TopUpWalletCommand(wallet.Id, 500, "same-key"), CancellationToken.None);
        var transfer = await Transfer().Handle(
            new RequestTransferCommand(wallet.Id, recipient.Id, 100, "k"), CancellationToken.None);
        var withdrawal = await Withdraw().Handle(
            new RequestWithdrawalCommand(wallet.Id, 100, "bank-ref", "k"), CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, topUp.Status);
        Assert.Equal(ResultStatus.Forbidden, transfer.Status);
        Assert.Equal(ResultStatus.Forbidden, withdrawal.Status);
        Assert.Equal(Money.Of(10_000), wallet.Balance); // a top-up is credited only when the card gateway approves
        Assert.Equal(Money.Of(10_000), wallet.AvailableBalance);
        _ports.TopUps.Received(1).Add(Arg.Any<Wallet.Domain.TopUps.TopUp>()); // Alice's, not Mallory's
        _ports.Transfers.DidNotReceiveWithAnyArgs().Add(default!);
        _ports.Withdrawals.DidNotReceiveWithAnyArgs().Add(default!);
        await _ports.UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Anyones_wallet_can_receive_a_transfer()
    {
        var wallet = _ports.Wallet(10_000, Alice);
        var unowned = _ports.Wallet(ownerId: null);
        _ports.Caller.Customer(Alice);

        var result = await Transfer().Handle(
            new RequestTransferCommand(wallet.Id, unowned.Id, 100, "k"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
    }

    // ---- reading transfers and withdrawals -------------------------------------------------------

    [Fact]
    public async Task Both_parties_and_operators_read_a_transfer_and_nobody_else()
    {
        var sender = _ports.Wallet(10_000, Alice);
        var recipient = _ports.Wallet(ownerId: Bob);
        var transfer = Domain.Transfers.Transfer.Request(Guid.NewGuid(), sender, recipient, Money.Of(100), _ports.Clock);
        _ports.Reads.GetTransferAsync(transfer.Id, Arg.Any<CancellationToken>()).Returns(transfer);

        var statuses = new Dictionary<string, ResultStatus>();
        foreach (var (name, signIn) in new (string, Action)[]
                 {
                     ("sender", () => _ports.Caller.Customer(Alice)),
                     ("recipient", () => _ports.Caller.Customer(Bob)),
                     ("reader", () => _ports.Caller.Reader(Mallory)),
                     ("stranger", () => _ports.Caller.Customer(Mallory)),
                 })
        {
            signIn();
            statuses[name] = (await GetTransfer().Handle(new GetTransferQuery(transfer.Id), CancellationToken.None)).Status;
        }

        Assert.Equal(ResultStatus.Ok, statuses["sender"]);
        Assert.Equal(ResultStatus.Ok, statuses["recipient"]);
        Assert.Equal(ResultStatus.Ok, statuses["reader"]);
        Assert.Equal(ResultStatus.Forbidden, statuses["stranger"]);
    }

    [Fact]
    public async Task The_owner_and_operators_read_a_withdrawal_and_nobody_else()
    {
        var wallet = _ports.Wallet(10_000, Alice);
        var withdrawal = Withdrawal.Request(Guid.NewGuid(), wallet, Money.Of(100), "bank-ref", _ports.Clock);
        _ports.Reads.GetWithdrawalAsync(withdrawal.Id, Arg.Any<CancellationToken>()).Returns(withdrawal);

        _ports.Caller.Customer(Alice);
        var owner = await GetWithdrawal().Handle(new GetWithdrawalQuery(withdrawal.Id), CancellationToken.None);
        _ports.Caller.Reader(Bob);
        var reader = await GetWithdrawal().Handle(new GetWithdrawalQuery(withdrawal.Id), CancellationToken.None);
        _ports.Caller.Customer(Mallory);
        var stranger = await GetWithdrawal().Handle(new GetWithdrawalQuery(withdrawal.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, owner.Status);
        Assert.Equal(ResultStatus.Ok, reader.Status);
        Assert.Equal(ResultStatus.Forbidden, stranger.Status);
    }

    [Fact]
    public async Task A_top_up_is_read_by_its_wallets_owner_and_operators_only()
    {
        var wallet = _ports.Wallet(ownerId: Alice);
        var topUp = Wallet.Domain.TopUps.TopUp.Request(Guid.NewGuid(), wallet, Money.Of(100), _ports.Clock);
        _ports.Reads.GetTopUpAsync(topUp.Id, Arg.Any<CancellationToken>()).Returns(topUp);

        _ports.Caller.Customer(Alice);
        var owner = await GetTopUp().Handle(new GetTopUpQuery(topUp.Id), CancellationToken.None);
        _ports.Caller.Reader(Bob);
        var reader = await GetTopUp().Handle(new GetTopUpQuery(topUp.Id), CancellationToken.None);
        _ports.Caller.Customer(Mallory);
        var stranger = await GetTopUp().Handle(new GetTopUpQuery(topUp.Id), CancellationToken.None);
        var unknown = await GetTopUp().Handle(new GetTopUpQuery(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, owner.Status);
        Assert.Equal("Pending", owner.Value.Status);
        Assert.Equal(100, owner.Value.Amount);
        Assert.Equal(ResultStatus.Ok, reader.Status);
        Assert.Equal(ResultStatus.Forbidden, stranger.Status);
        Assert.Equal(ResultStatus.NotFound, unknown.Status);
    }

    [Fact]
    public async Task Queries_read_through_the_read_store_never_the_write_repositories()
    {
        var wallet = _ports.Wallet(1_000, Alice);
        _ports.Wallets.ClearReceivedCalls();
        _ports.Caller.Customer(Alice);

        var byId = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);
        var byCustomer = await Queries().Handle(new GetWalletByCustomerQuery(wallet.CustomerId), CancellationToken.None);
        var ledger = await Queries().Handle(new GetLedgerQuery(wallet.Id, 10), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, byId.Status);
        Assert.Equal(ResultStatus.Ok, byCustomer.Status);
        Assert.Equal(ResultStatus.Ok, ledger.Status);
        await _ports.Reads.Received(1).GetLedgerAsync(wallet.Id, 10, Arg.Any<CancellationToken>());
        Assert.Empty(_ports.Wallets.ReceivedCalls());
        Assert.Empty(_ports.Ledger.ReceivedCalls());
    }

    [Fact]
    public async Task The_service_itself_has_full_access()
    {
        var wallet = _ports.Wallet(10_000, Alice);

        var read = await Queries().Handle(new GetWalletQuery(wallet.Id), CancellationToken.None);
        var topUp = await TopUp().Handle(new TopUpWalletCommand(wallet.Id, 100, "k"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, read.Status);
        Assert.Equal(ResultStatus.Ok, topUp.Status);
    }
}
