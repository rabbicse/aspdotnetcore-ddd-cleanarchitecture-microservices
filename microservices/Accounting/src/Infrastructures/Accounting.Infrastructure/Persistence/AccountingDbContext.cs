using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Accounting.Infrastructure.Persistence;

/// <summary>
/// Accounting's general ledger on PostgreSQL (database <c>accounting</c>): the chart of accounts (<c>accounts</c>,
/// seeded), the journal (<c>journal_entries</c>, <c>journal_lines</c>), the settlement records
/// (<c>payout_outcomes</c>, <c>wallet_balance_reports</c>) and the idempotent inbox of Mehedi.EventBus.Outbox
/// (<c>inbox_messages</c>). Accounting publishes nothing, so there is no outbox.
/// </summary>
/// <remarks>
/// The journal and the settlement records are append-only: the migration adds triggers that reject UPDATE, DELETE and
/// TRUNCATE, and a deferred constraint trigger that rejects an unbalanced entry at commit. Every model change needs a
/// migration (<c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/Accounting.Infrastructure
/// --startup-project src/Presentation/Accounting.API --output-dir Persistence/Migrations</c>).
/// </remarks>
public class AccountingDbContext : DbContext
{
    public AccountingDbContext(DbContextOptions<AccountingDbContext> options) : base(options) { }

    /// <summary>For derived contexts (tests).</summary>
    protected AccountingDbContext(DbContextOptions options) : base(options) { }

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();

    public DbSet<JournalLine> JournalLines => Set<JournalLine>();

    public DbSet<PayoutOutcome> PayoutOutcomes => Set<PayoutOutcome>();

    public DbSet<WalletBalanceReport> WalletBalanceReports => Set<WalletBalanceReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AccountingDbContext).Assembly);

        // inbox_messages: the ids of the events Accounting.Worker has handled, written in the handler's transaction.
        modelBuilder.AddInboxMessages();
    }
}
