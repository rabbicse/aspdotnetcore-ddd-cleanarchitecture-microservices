using Accounting.Application.UseCases.Posting;
using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Accounting.Application.UnitTests;

/// <summary>The ledger in memory: what the repositories hold after each save.</summary>
public sealed class InMemoryLedger : IJournalRepository, ISettlementRepository, IUnitOfWork
{
    public List<JournalEntry> Entries { get; } = [];

    public List<PayoutOutcome> Outcomes { get; } = [];

    public List<WalletBalanceReport> Reports { get; } = [];

    public int Saves { get; private set; }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));

    public Task<bool> ExistsAsync(string kind, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Entries.Any(entry => entry.Kind == kind && entry.SourceId == sourceId));

    public Task<JournalEntry?> FindAsync(Guid entryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Entries.FirstOrDefault(entry => entry.Id == entryId));

    public Task<JournalEntry?> FindBySourceAsync(Guid sourceId, IReadOnlyList<string> kinds, CancellationToken cancellationToken = default) =>
        Task.FromResult(Entries.FirstOrDefault(entry => entry.SourceId == sourceId && kinds.Contains(entry.Kind)));

    public void Add(JournalEntry entry) => Entries.Add(entry);

    public Task<PayoutOutcome?> FindPayoutOutcomeAsync(Guid withdrawalId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Outcomes.FirstOrDefault(outcome => outcome.Id == withdrawalId));

    public void Add(PayoutOutcome outcome) => Outcomes.Add(outcome);

    public Task<bool> BalanceReportExistsAsync(Guid topUpId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Reports.Any(report => report.Id == topUpId));

    public void Add(WalletBalanceReport report) => Reports.Add(report);

    public Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        Saves++;
        return Task.FromResult(true);
    }

    public void Dispose()
    {
    }

    public Task<RecordAccountingEventResult> RecordAsync(RecordAccountingEventCommand command) =>
        new RecordAccountingEventCommandHandler(this, this, this, Clock, NullLogger<RecordAccountingEventCommandHandler>.Instance)
            .Handle(command, CancellationToken.None);

    /// <summary>Credits minus debits on <paramref name="account"/>, optionally of one wallet.</summary>
    public long Net(string account, Guid? walletId = null) => Entries
        .SelectMany(entry => entry.Lines)
        .Where(line => line.AccountCode == account && (walletId is null || line.WalletId == walletId))
        .Sum(line => line.CreditMinusDebit);

    /// <summary>A wallet's sub-ledger: customer-wallets + customer-holds (Wallet's balance, holds included).</summary>
    public long WalletTotal(Guid walletId) => Entries.SelectMany(entry => entry.Lines)
        .Where(line => line.WalletId == walletId)
        .Sum(line => line.CreditMinusDebit);
}
