using System.Collections.Concurrent;
using System.Diagnostics;
using Npgsql;
using Xunit.Abstractions;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>The claim on real PostgreSQL: FOR UPDATE SKIP LOCKED and leases.</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class PayoutClaimStoreTests(PostgresFixture database, ITestOutputHelper output) : IAsyncLifetime
{
    public Task InitializeAsync() => database.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_claim_skips_rows_another_transaction_has_locked_instead_of_waiting()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var locked = await harness.RequestAsync();
        var free1 = await harness.RequestAsync();
        var free2 = await harness.RequestAsync();

        // Another processor in the middle of its claim: it holds the row lock on one payout.
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("SELECT id FROM payouts WHERE id = @id FOR UPDATE", connection, transaction))
        {
            command.Parameters.AddWithValue("id", locked.PayoutId);
            Assert.NotNull(await command.ExecuteScalarAsync());
        }

        var stopwatch = Stopwatch.StartNew();
        var claims = await harness.ClaimAsync("processor-b", 10).WaitAsync(TimeSpan.FromSeconds(10));
        output.WriteLine($"claim beside a locked row took {stopwatch.ElapsedMilliseconds} ms");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), "the claim waited on the locked row"); // no waiting

        Assert.Equal(
            new[] { free1.PayoutId, free2.PayoutId }.Order(),
            claims.Select(claim => claim.PayoutId).Order());
        await transaction.RollbackAsync();

        Assert.Equal(locked.PayoutId, Assert.Single(await harness.ClaimAsync("processor-b", 10)).PayoutId);
    }

    [Fact]
    public async Task Competing_processors_never_claim_the_same_payout()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        const int Payouts = 200;
        for (var i = 0; i < Payouts; i++)
        {
            await harness.RequestAsync();
        }

        var claimed = new ConcurrentBag<(string Processor, Guid PayoutId)>();
        var processors = Enumerable.Range(1, 6).Select(n => Task.Run(async () =>
        {
            var id = $"processor-{n}";
            while (true)
            {
                var claims = await harness.ClaimAsync(id, 7);
                if (claims.Count == 0)
                {
                    return;
                }

                foreach (var claim in claims)
                {
                    claimed.Add((id, claim.PayoutId));
                }
            }
        }));
        await Task.WhenAll(processors);

        Assert.Equal(Payouts, claimed.Count);
        Assert.Equal(Payouts, claimed.Select(c => c.PayoutId).Distinct().Count()); // nobody claimed one twice
        Assert.True(claimed.Select(c => c.Processor).Distinct().Count() > 1, "the work was shared");
    }

    [Fact]
    public async Task Competing_processors_pay_each_payout_exactly_once()
    {
        var bank = new HookedBank(_ => Task.Delay(5));
        await using var harness = new PostgresHarness(database, bank);
        const int Payouts = 60;
        var seeding = Stopwatch.StartNew();
        for (var i = 0; i < Payouts; i++)
        {
            await harness.RequestAsync();
        }

        output.WriteLine($"seeding {Payouts} payouts took {seeding.ElapsedMilliseconds} ms");

        var stopwatch = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(1, 4).Select(n => Task.Run(async () =>
        {
            var processor = harness.Processor($"processor-{n}");
            while ((await processor.ProcessDueAsync(CancellationToken.None)).Count > 0)
            {
            }
        })));
        output.WriteLine($"{Payouts} payouts by 4 processors took {stopwatch.ElapsedMilliseconds} ms");

        Assert.Equal(Payouts, bank.Calls);
        var outbox = await harness.OutboxAsync();
        Assert.Equal(Payouts, outbox.Count);
        Assert.All(outbox, message => Assert.Equal("payout.succeeded.v1", message.EventName));
        Assert.Equal(Payouts, outbox.Select(message => message.Key).Distinct().Count());
    }

    [Fact]
    public async Task A_leased_payout_is_claimed_again_only_after_the_lease_ends()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var requested = await harness.RequestAsync();

        Assert.Single(await harness.ClaimAsync("processor-a", 10));
        Assert.Empty(await harness.ClaimAsync("processor-b", 10));

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        var reclaimed = Assert.Single(await harness.ClaimAsync("processor-b", 10));
        Assert.Equal(requested.PayoutId, reclaimed.PayoutId);
    }

    [Fact]
    public async Task A_payout_that_is_not_due_yet_is_not_claimed()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        await harness.RequestAsync();

        Assert.Empty(await harness.ClaimAsync("processor-a", 10, now: harness.Now.AddSeconds(-1)));
        Assert.Single(await harness.ClaimAsync("processor-a", 10, now: harness.Now));
    }
}
