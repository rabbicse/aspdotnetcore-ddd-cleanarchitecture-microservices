using Accounting.Application.Abstractions;
using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Infrastructure.Messaging;
using Accounting.Infrastructure.Persistence;
using Mehedi.EventBus.Kafka;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Infrastructure.UnitTests;

/// <summary>The unit of work's append-only rule and duplicate detection, on SQLite in memory.</summary>
public sealed class LedgerStoreTests : IDisposable
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public LedgerStoreTests()
    {
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private AccountingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AccountingDbContext>().UseSqlite(_connection).Options);

    private static JournalEntry TopUp(Guid topUpId) => JournalEntry.Post(
        EntryKind.TopUp, topUpId, "wallet.topped-up.v1", Guid.NewGuid(), Currency.Create("BDT"), When, When, "top-up",
        [LineDraft.Debit(CardClearing, 100), LineDraft.Credit(CustomerWallets, 100, Guid.NewGuid())]);

    [Fact]
    public async Task The_chart_of_accounts_is_seeded()
    {
        await using var context = CreateContext();

        Assert.Equal(All.Select(a => a.Code).Order(), (await context.Accounts.Select(a => a.Code).ToListAsync()).Order());
    }

    [Fact]
    public async Task An_entry_and_its_lines_are_saved_together()
    {
        var topUpId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.JournalEntries.Add(TopUp(topUpId));
            await new UnitOfWork(context, NullLogger<UnitOfWork>.Instance).SaveChangesAsync();
        }

        await using var read = CreateContext();
        var entry = await read.JournalEntries.Include(e => e.Lines).SingleAsync(e => e.SourceId == topUpId);
        Assert.Equal(2, entry.Lines.Count);
    }

    [Fact]
    public async Task The_unit_of_work_refuses_to_update_or_delete_ledger_rows()
    {
        var topUpId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.JournalEntries.Add(TopUp(topUpId));
            await context.SaveChangesAsync();
        }

        await using var change = CreateContext();
        var entry = await change.JournalEntries.SingleAsync(e => e.SourceId == topUpId);
        change.JournalEntries.Remove(entry);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new UnitOfWork(change, NullLogger<UnitOfWork>.Instance).SaveChangesAsync());
        Assert.Contains("append-only", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_entry_with_the_same_business_key_is_a_duplicate()
    {
        var topUpId = Guid.NewGuid();
        await using (var first = CreateContext())
        {
            first.JournalEntries.Add(TopUp(topUpId));
            await new UnitOfWork(first, NullLogger<UnitOfWork>.Instance).SaveChangesAsync();
        }

        await using var second = CreateContext();
        second.JournalEntries.Add(TopUp(topUpId));
        await Assert.ThrowsAsync<DuplicateEntryException>(() => new UnitOfWork(second, NullLogger<UnitOfWork>.Instance).SaveChangesAsync());
    }

    [Fact]
    public async Task Kinds_and_currencies_are_stored_as_their_codes_and_read_back_as_value_objects()
    {
        var topUpId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.JournalEntries.Add(TopUp(topUpId));
            await new UnitOfWork(context, NullLogger<UnitOfWork>.Instance).SaveChangesAsync();
        }

        await using var read = CreateContext();
        var entry = await read.JournalEntries.AsNoTracking().Include(e => e.Lines).SingleAsync(e => e.SourceId == topUpId && e.Kind == EntryKind.TopUp);
        Assert.Same(EntryKind.TopUp, entry.Kind);
        Assert.Equal(Money.Create(100, "BDT"), entry.Total);
        Assert.All(entry.Lines, line => Assert.Equal(Currency.Create("BDT"), line.Currency));
        Assert.Contains("top-up", await read.Database.SqlQueryRaw<string>("SELECT kind AS \"Value\" FROM journal_entries").ToListAsync());
    }

    [Fact]
    public async Task A_transfer_or_withdrawal_cannot_end_both_ways_even_when_two_consumers_race()
    {
        var transferId = Guid.NewGuid();
        var wallet = Guid.NewGuid();
        var amount = Money.Create(100, "BDT");
        await using (var first = CreateContext())
        {
            first.JournalEntries.Add(JournalEntry.Post(PostingPolicy.TransferHold(transferId, wallet, amount), "e", null, When, When));
            first.JournalEntries.Add(JournalEntry.Post(PostingPolicy.TransferCompleted(transferId, wallet, Guid.NewGuid(), amount), "e", null, When, When));
            await new UnitOfWork(first, NullLogger<UnitOfWork>.Instance).SaveChangesAsync();
        }

        // The other consumer checked before the completion was saved, and now saves the release.
        await using var second = CreateContext();
        second.JournalEntries.Add(JournalEntry.Post(PostingPolicy.TransferReleased(transferId, wallet, amount, "sender-flagged"), "e", null, When, When));
        await Assert.ThrowsAsync<DuplicateEntryException>(() => new UnitOfWork(second, NullLogger<UnitOfWork>.Instance).SaveChangesAsync());
    }

    [Fact]
    public void The_consumer_reads_four_topics_in_group_accounting_and_dead_letters_to_accounting_dlq()
    {
        var options = new KafkaConsumerOptions();
        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal(("accounting", "accounting.dlq"), (options.GroupId, options.DeadLetterTopic));
        Assert.Equal(["wallet.events", "screening.requests", "payout.requests", "payout.results"], options.Topics);
    }
}
