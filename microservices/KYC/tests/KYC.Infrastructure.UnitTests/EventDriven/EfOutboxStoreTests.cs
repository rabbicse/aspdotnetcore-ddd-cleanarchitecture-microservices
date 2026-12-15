using KYC.EventDriven.Infrastructure;
using KYC.Write.MsSql.Infrastructure.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace KYC.Infrastructure.UnitTests.EventDriven;

public sealed class EfOutboxStoreTests : IDisposable
{
    private static readonly IntegrationEventRegistry Registry = new IntegrationEventRegistry().Register<ThingHappened>();
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public EfOutboxStoreTests()
    {
        _connection.Open();
        using var context = NewContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private MessagingContext NewContext() =>
        new(new DbContextOptionsBuilder<MessagingContext>().UseSqlite(_connection).Options);

    private async Task SeedAsync(params ThingHappened[] events)
    {
        await using var context = NewContext();
        var outbox = new EfOutbox<MessagingContext>(context, Registry);
        foreach (var integrationEvent in events)
        {
            outbox.Add(integrationEvent);
        }

        await context.SaveChangesAsync();
    }

    private static ThingHappened Event(string label, int secondsAgo = 10) =>
        new(Guid.NewGuid(), label) { OccurredOnUtc = Now.AddSeconds(-secondsAgo) };

    [Fact]
    public async Task Staged_events_are_saved_with_the_unit_of_work_not_before()
    {
        await using var context = NewContext();
        new EfOutbox<MessagingContext>(context, Registry).Add(Event("a"));

        Assert.Equal(0, await NewContext().Set<OutboxMessage>().CountAsync());

        await context.SaveChangesAsync();

        var stored = await NewContext().Set<OutboxMessage>().SingleAsync();
        Assert.Equal("test.thing-happened.v1", stored.Name);
        Assert.Contains("\"label\":\"a\"", stored.Payload);
    }

    [Fact]
    public async Task The_trace_context_is_stored_with_the_message()
    {
        using (var request = new System.Diagnostics.Activity("request").SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C).Start())
        {
            request.TraceStateString = "vendor=value";
            await SeedAsync(Event("a"));
        }

        var stored = await NewContext().Set<OutboxMessage>().SingleAsync();
        Assert.StartsWith("00-", stored.TraceParent);
        Assert.Equal("vendor=value", stored.TraceState);
    }

    [Fact]
    public async Task The_backlog_counts_pending_and_dead_lettered_messages_and_finds_the_oldest_pending()
    {
        await SeedAsync(Event("published", 60), Event("oldest-pending", 30), Event("pending", 5), Event("dead", 90));
        await using var context = NewContext();
        var store = new EfOutboxStore<MessagingContext>(context);
        var all = await context.Set<OutboxMessage>().AsNoTracking().ToListAsync();
        await store.MarkPublishedAsync(all.Single(m => m.Payload.Contains("\"published\"")), Now, default);
        await store.MarkFailedAsync(all.Single(m => m.Payload.Contains("\"dead\"")), "boom", Now, Now, maxAttempts: 1, default);

        var backlog = await ((IOutboxStore)store).GetBacklogAsync(default);

        Assert.Equal(new OutboxBacklog(2, 1, Now.AddSeconds(-30)), backlog);
    }

    [Fact]
    public async Task Claims_due_messages_oldest_first_up_to_the_batch_size()
    {
        await SeedAsync(Event("newest", 1), Event("oldest", 30), Event("middle", 10));
        await using var context = NewContext();

        var claimed = await new EfOutboxStore<MessagingContext>(context)
            .ClaimBatchAsync(2, TimeSpan.FromSeconds(30), Now, CancellationToken.None);

        Assert.Equal(2, claimed.Count);
        Assert.Contains("oldest", claimed[0].Payload);
        Assert.Contains("middle", claimed[1].Payload);
    }

    [Fact]
    public async Task A_claimed_message_is_not_claimed_again_until_its_lease_expires()
    {
        await SeedAsync(Event("a"));
        await using var first = NewContext();
        await using var second = NewContext();

        var one = await new EfOutboxStore<MessagingContext>(first).ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now, default);
        var competing = await new EfOutboxStore<MessagingContext>(second).ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now.AddSeconds(5), default);
        var afterLease = await new EfOutboxStore<MessagingContext>(second).ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now.AddSeconds(31), default);

        Assert.Single(one);
        Assert.Empty(competing);
        Assert.Single(afterLease);
    }

    [Fact]
    public async Task Published_messages_are_never_claimed_again()
    {
        await SeedAsync(Event("a"));
        await using var context = NewContext();
        var store = new EfOutboxStore<MessagingContext>(context);

        var claimed = await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now, default);
        await store.MarkPublishedAsync(claimed[0], Now, default);

        Assert.Empty(await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now.AddHours(1), default));
        Assert.NotNull((await NewContext().Set<OutboxMessage>().SingleAsync()).PublishedOnUtc);
    }

    [Fact]
    public async Task A_failed_message_waits_for_its_backoff_then_is_retried()
    {
        await SeedAsync(Event("a"));
        await using var context = NewContext();
        var store = new EfOutboxStore<MessagingContext>(context);
        var claimed = await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now, default);

        await store.MarkFailedAsync(claimed[0], "boom", Now, Now.AddSeconds(60), maxAttempts: 3, default);

        var stored = await NewContext().Set<OutboxMessage>().SingleAsync();
        Assert.Equal(1, stored.Attempts);
        Assert.Equal("boom", stored.LastError);
        Assert.Null(stored.DeadLetteredOnUtc);
        Assert.Empty(await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now.AddSeconds(30), default));
        Assert.Single(await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(30), Now.AddSeconds(61), default));
    }

    [Fact]
    public async Task A_message_is_dead_lettered_after_the_maximum_attempts_and_no_longer_claimed()
    {
        await SeedAsync(Event("a"));
        await using var context = NewContext();
        var store = new EfOutboxStore<MessagingContext>(context);

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var claimed = await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(1), Now.AddMinutes(attempt), default);
            await store.MarkFailedAsync(claimed[0], "boom", Now.AddMinutes(attempt), Now.AddMinutes(attempt), maxAttempts: 2, default);
        }

        var stored = await NewContext().Set<OutboxMessage>().SingleAsync();
        Assert.NotNull(stored.DeadLetteredOnUtc);
        Assert.Empty(await store.ClaimBatchAsync(10, TimeSpan.FromSeconds(1), Now.AddDays(1), default));
    }

    private sealed class MessagingContext(DbContextOptions<MessagingContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.AddOutboxMessages();
    }
}
