using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Partners.Application.UseCases.BankPayments;
using Partners.Application.UseCases.CardCharges;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Domain.SeedWork;

namespace Partners.Infrastructure.UnitTests;

/// <summary>
/// Two requests for one key handled at once (two scopes that loaded the same row): the <c>version</c> token lets only
/// the first commit; the other is a <see cref="ConcurrencyConflictException"/> and the consumer retries it.
/// </summary>
public class ConcurrencyTests
{
    private static readonly DateTime Now = PartnersHarness.Start.UtcDateTime;

    [Fact]
    public async Task Of_two_calls_for_one_bank_key_only_the_first_commits()
    {
        await using var harness = new PartnersHarness();
        var payoutId = Guid.NewGuid();
        var amount = Money.Create(25_000, "BDT");
        await harness.SendAsync(new PayToBankCommand(payoutId, 1, 25_000, "BDT", "FLAKY-1")); // unavailable: the row exists

        await using var first = harness.Services.CreateAsyncScope();
        await using var second = harness.Services.CreateAsyncScope();
        var mine = (await first.ServiceProvider.GetRequiredService<IBankPaymentRepository>().GetAsync(payoutId, CancellationToken.None))!;
        var theirs = (await second.ServiceProvider.GetRequiredService<IBankPaymentRepository>().GetAsync(payoutId, CancellationToken.None))!;
        mine.Call(2, amount, _ => BankBehaviour.Accept, Now);
        theirs.Call(2, amount, _ => BankBehaviour.Decline, Now);

        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        var stored = await harness.QueryAsync(db => db.BankPayments.AsNoTracking().SingleAsync(p => p.Id == payoutId));
        Assert.Equal((2, BankPaymentOutcome.Accepted), (stored.Calls, stored.Outcome!.Value)); // the loser changed nothing
    }

    [Fact]
    public async Task Of_two_repeats_for_one_top_up_only_the_first_commits()
    {
        await using var harness = new PartnersHarness();
        var topUpId = Guid.NewGuid();
        var amount = Money.Create(5_000, "BDT");
        await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 5_000, "BDT"));

        await using var first = harness.Services.CreateAsyncScope();
        await using var second = harness.Services.CreateAsyncScope();
        var mine = (await first.ServiceProvider.GetRequiredService<ICardChargeRepository>().GetAsync(topUpId, CancellationToken.None))!;
        var theirs = (await second.ServiceProvider.GetRequiredService<ICardChargeRepository>().GetAsync(topUpId, CancellationToken.None))!;
        mine.Repeat(amount, Now);
        theirs.Repeat(amount, Now);

        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());

        var stored = await harness.QueryAsync(db => db.CardCharges.AsNoTracking().SingleAsync(c => c.Id == topUpId));
        Assert.Equal(2, stored.Requests);
    }
}
