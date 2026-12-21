using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Infrastructure.IntegrationTests;

/// <summary>The database's own guards (LedgerGuards): append-only tables and balanced entries, on real PostgreSQL.</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class LedgerGuardTests(PostgresFixture database)
{
    private static readonly DateTime When = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

    private static async Task<JournalEntry> SeedTopUpAsync(string connectionString)
    {
        var entry = JournalEntry.Post(EntryKind.TopUp, Guid.NewGuid(), "wallet.topped-up.v1", Guid.NewGuid(), Currency.Create("BDT"), When, When,
            "top-up", [LineDraft.Debit(CardClearing, 100), LineDraft.Credit(CustomerWallets, 100, Guid.NewGuid())]);
        await using var context = PostgresFixture.CreateDbContext(connectionString);
        context.JournalEntries.Add(entry);
        await context.SaveChangesAsync();
        return entry;
    }

    private static async Task<PostgresException> SqlFailsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
    }

    [Theory]
    [InlineData("UPDATE journal_entries SET amount = amount + 1")]
    [InlineData("UPDATE journal_lines SET amount = 1")]
    [InlineData("DELETE FROM journal_lines")]
    [InlineData("DELETE FROM journal_entries")]
    [InlineData("TRUNCATE journal_entries CASCADE")]
    [InlineData("TRUNCATE journal_lines")]
    public async Task History_cannot_be_changed(string sql)
    {
        var connectionString = await database.CreateDatabaseAsync();
        await SeedTopUpAsync(connectionString);

        var error = await SqlFailsAsync(connectionString, sql);

        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState, error.SqlState);
        Assert.Contains("append-only", error.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settlement_records_cannot_be_changed_either()
    {
        var connectionString = await database.CreateDatabaseAsync();
        await using (var context = PostgresFixture.CreateDbContext(connectionString))
        {
            context.PayoutOutcomes.Add(Domain.Settlements.PayoutOutcome.Record(Guid.NewGuid(), Guid.NewGuid(), true, null, Guid.NewGuid(), When, When));
            context.WalletBalanceReports.Add(Domain.Settlements.WalletBalanceReport.Record(Guid.NewGuid(), Guid.NewGuid(), Money.Create(5, "BDT"), When));
            await context.SaveChangesAsync();
        }

        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState,
            (await SqlFailsAsync(connectionString, "UPDATE payout_outcomes SET succeeded = false")).SqlState);
        Assert.Equal(PostgresErrorCodes.ObjectNotInPrerequisiteState,
            (await SqlFailsAsync(connectionString, "DELETE FROM wallet_balance_reports")).SqlState);
    }

    [Fact]
    public async Task An_unbalanced_entry_written_by_hand_is_rejected_at_commit()
    {
        var connectionString = await database.CreateDatabaseAsync();
        var id = Guid.NewGuid();
        var source = Guid.NewGuid();

        var error = await SqlFailsAsync(connectionString, $"""
            BEGIN;
            INSERT INTO journal_entries (id, kind, source_id, source_event, currency, amount, effective_at, recorded_at, description, posted_by)
            VALUES ('{id}', 'top-up', '{source}', 'manual', 'BDT', 100, now(), now(), 'by hand', 'someone');
            INSERT INTO journal_lines (entry_id, line_number, account_code, side, amount, currency, effective_at, source_id)
            SELECT '{id}', 1, 'card-clearing', 'Debit', 100, 'BDT', effective_at, '{source}' FROM journal_entries WHERE id = '{id}';
            INSERT INTO journal_lines (entry_id, line_number, account_code, side, amount, currency, effective_at, source_id)
            SELECT '{id}', 2, 'customer-wallets', 'Credit', 90, 'BDT', effective_at, '{source}' FROM journal_entries WHERE id = '{id}';
            COMMIT;
            """);

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        await using var context = PostgresFixture.CreateDbContext(connectionString);
        Assert.False(await context.JournalEntries.AnyAsync());
    }

    [Fact]
    public async Task An_entry_without_lines_is_rejected_at_commit()
    {
        var connectionString = await database.CreateDatabaseAsync();

        var error = await SqlFailsAsync(connectionString, $"""
            INSERT INTO journal_entries (id, kind, source_id, source_event, currency, amount, effective_at, recorded_at, description, posted_by)
            VALUES ('{Guid.NewGuid()}', 'top-up', '{Guid.NewGuid()}', 'manual', 'BDT', 100, now(), now(), 'no lines', 'someone');
            """);

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task The_unit_of_work_saves_a_balanced_entry_through_the_deferred_check()
    {
        var connectionString = await database.CreateDatabaseAsync();
        var entry = await SeedTopUpAsync(connectionString);

        await using var context = PostgresFixture.CreateDbContext(connectionString);
        Assert.Equal(2, await context.JournalLines.CountAsync(line => line.EntryId == entry.Id));
        Assert.Equal(All.Count, await context.Accounts.CountAsync());
    }
}
