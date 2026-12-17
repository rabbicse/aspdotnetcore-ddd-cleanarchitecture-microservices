using Accounting.Application.Abstractions;
using Accounting.Domain.Journal;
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
        EntryKind.TopUp, topUpId, "wallet.topped-up.v1", Guid.NewGuid(), "BDT", When, When, "top-up",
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
    public void The_consumer_reads_four_topics_in_group_accounting_and_dead_letters_to_accounting_dlq()
    {
        var options = new KafkaConsumerOptions();
        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal(("accounting", "accounting.dlq"), (options.GroupId, options.DeadLetterTopic));
        Assert.Equal(["wallet.events", "screening.requests", "payout.requests", "payout.results"], options.Topics);
    }
}
