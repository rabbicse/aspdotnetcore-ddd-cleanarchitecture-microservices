using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.UseCases.Activity;
using Wallet.Application.UseCases.Activity.Commands;
using Wallet.Application.UseCases.Activity.Queries;

namespace Wallet.Application.UnitTests;

/// <summary>
/// The activity feed's use cases (docs/wallet/README.md, "Activity feed"): the projection from Wallet's events, the
/// page token, and the query's ownership, paging and failure answers. The store is substituted.
/// </summary>
public class WalletActivityTests
{
    private const string Alice = "user-alice";
    private static readonly DateTime At = new(2026, 12, 16, 9, 30, 0, DateTimeKind.Utc);

    private readonly Ports _ports = new();
    private readonly IWalletActivityStore _store = Substitute.For<IWalletActivityStore>();

    public WalletActivityTests() => _store.IsEnabled.Returns(true);

    // ---- projection ------------------------------------------------------------------------------

    [Fact]
    public void A_completed_transfer_gives_a_debit_for_the_sender_and_a_credit_for_the_recipient()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var transfer = Guid.NewGuid();
        var @event = new TransferCompletedIntegrationEvent(transfer, sender, Guid.NewGuid(), recipient, Guid.NewGuid(), 2_500, "BDT")
        {
            OccurredOnUtc = At,
        };

        var entries = WalletActivityProjection.EntriesFor(@event);

        Assert.Collection(entries,
            sent =>
            {
                Assert.Equal((sender, WalletActivityKind.TransferSent, recipient, -2_500L), (sent.WalletId, sent.Kind, sent.CounterpartyWalletId, sent.BalanceChange));
                Assert.Equal(transfer, sent.ReferenceId);
            },
            received =>
            {
                Assert.Equal((recipient, WalletActivityKind.TransferReceived, sender, 2_500L), (received.WalletId, received.Kind, received.CounterpartyWalletId, received.BalanceChange));
                Assert.Equal(transfer, received.ReferenceId);
            });
        Assert.All(entries, entry =>
        {
            Assert.Equal(@event.EventId, entry.EventId);
            Assert.Equal(At, entry.OccurredAt);
            Assert.Equal(202612, entry.Month);
        });
    }

    [Fact]
    public void Money_events_change_the_balance_and_the_others_do_not()
    {
        var wallet = Guid.NewGuid();
        var id = Guid.NewGuid();

        var credited = Single(new WalletToppedUpIntegrationEvent(wallet, Guid.NewGuid(), id, 1_000, "BDT", 4_000));
        var declined = Single(new TopUpDeclinedIntegrationEvent(wallet, Guid.NewGuid(), id, 1_000, "BDT", "card-declined"));
        var paid = Single(new WithdrawalCompletedIntegrationEvent(id, wallet, Guid.NewGuid(), 700, "BDT"));
        var failed = Single(new WithdrawalFailedIntegrationEvent(id, wallet, Guid.NewGuid(), 700, "BDT", "bank-rejected"));
        var rejected = Single(new TransferRejectedIntegrationEvent(id, wallet, Guid.NewGuid(), 300, "BDT", "sanctions-hit"));
        var opened = Single(new WalletOpenedIntegrationEvent(wallet, Guid.NewGuid(), "BDT"));

        Assert.Equal((WalletActivityKind.ToppedUp, 1_000L, 4_000L), (credited.Kind, credited.BalanceChange, credited.BalanceAfter));
        Assert.Equal((WalletActivityKind.TopUpDeclined, 0L, "card-declined"), (declined.Kind, declined.BalanceChange, declined.ReasonCode));
        Assert.Equal((WalletActivityKind.WithdrawalCompleted, -700L), (paid.Kind, paid.BalanceChange));
        Assert.Equal((WalletActivityKind.WithdrawalFailed, 0L, "bank-rejected"), (failed.Kind, failed.BalanceChange, failed.ReasonCode));
        Assert.Equal((WalletActivityKind.TransferRejected, 0L, "sanctions-hit"), (rejected.Kind, rejected.BalanceChange, rejected.ReasonCode));
        Assert.Equal((WalletActivityKind.Opened, wallet, 0L), (opened.Kind, opened.ReferenceId, opened.Amount));
        Assert.All([credited, declined, paid, failed, rejected, opened], entry => Assert.Equal(wallet, entry.WalletId));
    }

    [Fact]
    public void Request_events_are_not_activity()
    {
        Assert.Empty(WalletActivityProjection.EntriesFor(
            new CardChargeRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 100, "BDT")));
        Assert.DoesNotContain(typeof(PayoutRequestedIntegrationEvent), WalletActivityProjection.ProjectedEvents);
    }

    [Fact]
    public void Every_kind_has_a_stable_name_that_reads_back()
    {
        foreach (var kind in Enum.GetValues<WalletActivityKind>())
        {
            Assert.Equal(kind, WalletActivityKinds.Parse(kind.Name()));
        }

        Assert.Equal("transfer-received", WalletActivityKind.TransferReceived.Name());
        Assert.Throws<FormatException>(() => WalletActivityKinds.Parse("credited"));
    }

    // ---- the projection command ------------------------------------------------------------------

    [Fact]
    public async Task Projecting_writes_the_rows_of_the_event()
    {
        var @event = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1_000, "BDT", 1_000);

        var result = await new ProjectWalletActivityCommandHandler(_store).Handle(new ProjectWalletActivityCommand(@event), CancellationToken.None);

        Assert.Equal((ResultStatus.Ok, 1), (result.Status, result.Value));
        await _store.Received(1).AppendAsync(
            Arg.Is<IReadOnlyList<WalletActivityEntry>>(rows => rows.Count == 1 && rows[0].EventId == @event.EventId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Projecting_while_the_store_is_down_is_unavailable_so_the_consumer_waits()
    {
        _store.AppendAsync(Arg.Any<IReadOnlyList<WalletActivityEntry>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WalletActivityStoreUnavailableException("no host"));
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT");

        var result = await new ProjectWalletActivityCommandHandler(_store).Handle(new ProjectWalletActivityCommand(@event), CancellationToken.None);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task An_event_that_is_not_activity_writes_nothing()
    {
        var @event = new CardChargeRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 100, "BDT");

        var result = await new ProjectWalletActivityCommandHandler(_store).Handle(new ProjectWalletActivityCommand(@event), CancellationToken.None);

        Assert.Equal((ResultStatus.Ok, 0), (result.Status, result.Value));
        await _store.DidNotReceiveWithAnyArgs().AppendAsync(default!, default);
    }

    // ---- page token ------------------------------------------------------------------------------

    [Fact]
    public void A_page_token_reads_back_for_its_wallet_only()
    {
        var wallet = Guid.NewGuid();
        var position = new WalletActivityPosition(202611, [1, 2, 3, 250]);

        var token = WalletActivityPageToken.Encode(wallet, position);

        Assert.True(WalletActivityPageToken.TryDecode(token, wallet, out var read));
        Assert.Equal(202611, read!.Month);
        Assert.Equal(position.Cursor, read.Cursor);
        Assert.DoesNotContain('=', token);
        Assert.DoesNotContain('/', token);
        Assert.False(WalletActivityPageToken.TryDecode(token, Guid.NewGuid(), out _));
    }

    [Fact]
    public void A_token_without_a_cursor_starts_at_the_top_of_its_month()
    {
        var wallet = Guid.NewGuid();

        Assert.True(WalletActivityPageToken.TryDecode(
            WalletActivityPageToken.Encode(wallet, new WalletActivityPosition(202501, null)), wallet, out var read));
        Assert.Equal(new WalletActivityPosition(202501, null), read);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64 !")]
    [InlineData("AQ")]
    [InlineData("AgAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // version 2
    public void Malformed_tokens_are_refused(string token)
    {
        Assert.False(WalletActivityPageToken.IsWellFormed(token));
    }

    [Fact]
    public void A_token_with_an_impossible_month_is_refused()
    {
        var token = WalletActivityPageToken.Encode(Guid.NewGuid(), new WalletActivityPosition(202613, null));

        Assert.False(WalletActivityPageToken.IsWellFormed(token));
    }

    // ---- the query -------------------------------------------------------------------------------

    [Fact]
    public async Task The_owner_reads_a_page_and_gets_the_next_token()
    {
        var wallet = _ports.Wallet(0, Alice);
        _ports.Caller.Customer(Alice);
        var entry = new WalletActivityEntry(wallet.Id, Guid.NewGuid(), At, WalletActivityKind.Opened, wallet.Id, null, 0, 0, "BDT", 0, null);
        _store.ReadAsync(wallet.Id, 1, null, Arg.Any<CancellationToken>())
            .Returns(new WalletActivityPage([entry], new WalletActivityPosition(202611, null)));

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id, 1), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal(("opened", entry.EventId), (item.Kind, item.EventId));
        Assert.True(WalletActivityPageToken.TryDecode(result.Value.NextPageState, wallet.Id, out var next));
        Assert.Equal(202611, next!.Month);
    }

    [Fact]
    public async Task The_next_page_starts_where_the_token_says()
    {
        var wallet = _ports.Wallet();
        var from = new WalletActivityPosition(202610, [9, 9]);
        _store.ReadAsync(wallet.Id, 20, Arg.Any<WalletActivityPosition?>(), Arg.Any<CancellationToken>())
            .Returns(new WalletActivityPage([], null));

        var result = await Query().Handle(
            new GetWalletActivityQuery(wallet.Id, 20, WalletActivityPageToken.Encode(wallet.Id, from)), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Value.NextPageState);
        await _store.Received(1).ReadAsync(
            wallet.Id, 20, Arg.Is<WalletActivityPosition?>(p => p!.Month == 202610 && p.Cursor!.SequenceEqual(from.Cursor!)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Someone_else_is_forbidden_and_the_feed_is_not_read()
    {
        var wallet = _ports.Wallet(0, Alice);
        _ports.Caller.Customer("user-mallory");

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
        await _store.DidNotReceiveWithAnyArgs().ReadAsync(default, default, default, default);
    }

    [Fact]
    public async Task An_operator_reads_any_wallet()
    {
        var wallet = _ports.Wallet(0, Alice);
        _ports.Caller.Reader("ops-1");
        _store.ReadAsync(wallet.Id, Arg.Any<int>(), null, Arg.Any<CancellationToken>()).Returns(new WalletActivityPage([], null));

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
    }

    [Fact]
    public async Task An_unknown_wallet_is_not_found()
    {
        var result = await Query().Handle(new GetWalletActivityQuery(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task Another_wallets_token_is_invalid()
    {
        var wallet = _ports.Wallet();
        var token = WalletActivityPageToken.Encode(Guid.NewGuid(), new WalletActivityPosition(202612, null));

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id, 10, token), CancellationToken.None);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task A_cursor_the_store_rejects_is_invalid()
    {
        var wallet = _ports.Wallet();
        _store.ReadAsync(wallet.Id, Arg.Any<int>(), Arg.Any<WalletActivityPosition?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidActivityCursorException("bad"));
        var token = WalletActivityPageToken.Encode(wallet.Id, new WalletActivityPosition(202612, [1]));

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id, 10, token), CancellationToken.None);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task A_store_that_is_down_is_unavailable()
    {
        var wallet = _ports.Wallet();
        _store.ReadAsync(wallet.Id, Arg.Any<int>(), Arg.Any<WalletActivityPosition?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WalletActivityStoreUnavailableException("no host"));

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.Contains(WalletActivityMessages.Unavailable, result.Errors);
    }

    [Fact]
    public async Task A_feed_that_is_turned_off_answers_unavailable_before_reading_anything()
    {
        _store.IsEnabled.Returns(false);
        var wallet = _ports.Wallet();

        var result = await Query().Handle(new GetWalletActivityQuery(wallet.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.Contains(WalletActivityMessages.TurnedOff, result.Errors);
        await _ports.Reads.DidNotReceiveWithAnyArgs().GetWalletAsync(default, default);
    }

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(501, null, false)]
    [InlineData(500, null, true)]
    [InlineData(10, "%%%", false)]
    public void The_validator_checks_limit_and_token_shape(int limit, string? pageState, bool valid)
    {
        var outcome = new GetWalletActivityQueryValidator().Validate(new GetWalletActivityQuery(Guid.NewGuid(), limit, pageState));

        Assert.Equal(valid, outcome.IsValid);
    }

    private GetWalletActivityQueryHandler Query() => new(_ports.Reads, _store, _ports.Caller);

    private static WalletActivityEntry Single(Mehedi.EventBus.IntegrationEvent @event) =>
        Assert.Single(WalletActivityProjection.EntriesFor(@event));
}
