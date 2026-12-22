using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Screening.Application.IntegrationEvents.Consumed;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>
/// Screening's persistence and outbox on a real PostgreSQL: the migrations, the unique indexes, and the worker's
/// consume → screen → stage pipeline committing (or rolling back) check, outbox row and inbox mark together.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ScreeningPersistenceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string KycCustomers = "kyc.customers";
    private const string Requests = "screening.requests";

    [Fact]
    public async Task The_migrations_create_the_checks_outbox_and_inbox_tables()
    {
        await using var context = postgres.CreateContext();

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await context.Set<ScreeningCheck>().CountAsync(c => c.CustomerId == Guid.NewGuid()));
        Assert.True(await context.Set<OutboxMessage>().CountAsync() >= 0);
        Assert.True(await context.Set<InboxMessage>().CountAsync() >= 0);
    }

    [Fact]
    public async Task A_flagged_customer_commits_check_outbox_row_and_inbox_mark_together()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Ivan", "Sanctioned", "Pending");

        Assert.Equal(DispatchOutcome.Handled, await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", created));

        await using var context = postgres.CreateContext();
        var check = await context.Set<ScreeningCheck>().SingleAsync(c => c.CustomerId == created.CustomerId);
        Assert.Equal(ScreeningStatus.Flagged, check.Status);
        Assert.Equal(ReasonCodes.SanctionsMatch, check.ReasonCode);
        Assert.Equal(DateTimeKind.Utc, check.ScreenedOnUtc.Kind);
        Assert.Equal(created.OccurredOnUtc, check.RequestedOnUtc, TimeSpan.FromMilliseconds(1));

        var message = await context.Set<OutboxMessage>().SingleAsync(m => m.Key == created.CustomerId.ToString());
        Assert.Equal("screening.results", message.Topic);
        Assert.Equal("screening.customer-flagged.v1", message.EventName);
        Assert.Null(message.PublishedOnUtc);
        Assert.DoesNotContain("ivan", message.Payload, StringComparison.OrdinalIgnoreCase);

        Assert.True(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == created.EventId && m.Consumer == PostgresFixture.Consumer));
    }

    [Fact]
    public async Task A_redelivered_event_is_skipped_by_the_inbox()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");

        await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", created);
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", created);

        await using var context = postgres.CreateContext();
        Assert.Equal(1, await context.Set<ScreeningCheck>().CountAsync(c => c.CustomerId == created.CustomerId));
        Assert.Equal(1, await context.Set<OutboxMessage>().CountAsync(m => m.Key == created.CustomerId.ToString()));
    }

    [Fact]
    public async Task A_transfer_to_a_flagged_recipient_is_flagged_once()
    {
        var recipient = Guid.NewGuid();
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(recipient, "Olga", "Embargo", "Pending"));
        var request = new TransferScreeningRequestedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), recipient, 20_000, "BDT");

        await postgres.DispatchAsync(Requests, "wallet.transfer-screening-requested.v1", request);
        await postgres.DispatchAsync(Requests, "wallet.transfer-screening-requested.v1", request with { EventId = Guid.CreateVersion7() });

        await using var context = postgres.CreateContext();
        var check = await context.Set<ScreeningCheck>().SingleAsync(c => c.TransferId == request.TransferId);
        Assert.Equal(ReasonCodes.RecipientFlagged, check.ReasonCode);
        Assert.Equal(20_000, check.Amount);
        var message = await context.Set<OutboxMessage>().SingleAsync(m => m.Key == request.TransferId.ToString());
        Assert.Equal("screening.transfer-flagged.v1", message.EventName);
        Assert.Equal(check.Id, message.Id);
        Assert.Contains("\"reasonCode\":\"recipient-flagged\"", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transfer_asked_about_again_after_publishing_requeues_the_same_result()
    {
        var request = new TransferScreeningRequestedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 6_000_000, "BDT");
        await postgres.DispatchAsync(Requests, "wallet.transfer-screening-requested.v1", request);
        await using (var context = postgres.CreateContext())
        {
            var published = await context.Set<OutboxMessage>().SingleAsync(m => m.Key == request.TransferId.ToString());
            published.PublishedOnUtc = DateTime.UtcNow;
            published.Attempts = 1;
            await context.SaveChangesAsync();
        }

        var second = request with { EventId = Guid.CreateVersion7() };
        Assert.Equal(DispatchOutcome.Handled, await postgres.DispatchAsync(Requests, "wallet.transfer-screening-requested.v1", second));

        await using (var context = postgres.CreateContext())
        {
            var check = await context.Set<ScreeningCheck>().SingleAsync(c => c.TransferId == request.TransferId);
            var message = await context.Set<OutboxMessage>().SingleAsync(m => m.Key == request.TransferId.ToString());
            Assert.Equal(check.Id, message.Id);
            Assert.Null(message.PublishedOnUtc);
            Assert.Equal(0, message.Attempts);
            Assert.Equal("screening.transfer-flagged.v1", message.EventName);
            Assert.True(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == second.EventId));
        }
    }

    [Fact]
    public async Task One_customer_details_version_is_screened_once_and_an_older_one_is_skipped()
    {
        var customerId = Guid.NewGuid();
        // Sub-microsecond ticks on purpose: PostgreSQL keeps microseconds, the comparison must still match.
        var at = new DateTime(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);
        var created = new CustomerCreatedIntegrationEvent(customerId, "Ivan", "Sanctioned", "Pending") { OccurredOnUtc = at };
        var updated = new CustomerUpdatedIntegrationEvent(customerId, "Ivan", "Rahman", "Pending") { OccurredOnUtc = at.AddSeconds(1) };

        await postgres.DispatchAsync(KycCustomers, "kyc.customer-updated.v1", updated);
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-updated.v1", updated with { EventId = Guid.CreateVersion7() });
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", created);

        await using var context = postgres.CreateContext();
        var check = await context.Set<ScreeningCheck>().SingleAsync(c => c.CustomerId == customerId);
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        Assert.Equal(1, await context.Set<OutboxMessage>().CountAsync(m => m.Key == customerId.ToString()));
    }

    [Fact]
    public async Task The_database_refuses_a_second_check_of_one_customer_details_version()
    {
        var customerId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);
        ScreeningCheck Customer() => ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From("Rahim", "Uddin"), DemoSanctions.Candidates, Guid.NewGuid(), at, at);

        await using (var context = postgres.CreateContext())
        {
            context.Add(Customer());
            await context.SaveChangesAsync();
        }

        await using (var context = postgres.CreateContext())
        {
            context.Add(Customer());
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task A_failing_message_leaves_nothing_behind()
    {
        var request = new TransferScreeningRequestedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, "USD");

        await Assert.ThrowsAnyAsync<Exception>(() => postgres.DispatchAsync(Requests, "wallet.transfer-screening-requested.v1", request));

        await using var context = postgres.CreateContext();
        Assert.False(await context.Set<ScreeningCheck>().AnyAsync(c => c.TransferId == request.TransferId));
        Assert.False(await context.Set<OutboxMessage>().AnyAsync(m => m.Key == request.TransferId.ToString()));
        Assert.False(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == request.EventId));
    }

    [Fact]
    public async Task The_database_refuses_a_second_check_for_a_transfer()
    {
        var transferId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);
        ScreeningCheck Transfer() => ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), transferId, Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), at, at);

        await using (var context = postgres.CreateContext())
        {
            context.Add(Transfer());
            await context.SaveChangesAsync();
        }

        await using (var context = postgres.CreateContext())
        {
            context.Add(Transfer());
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Customer_checks_do_not_collide_on_the_partial_transfer_index()
    {
        var customerId = Guid.NewGuid();
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(customerId, "Rahim", "Uddin", "Pending"));
        await postgres.DispatchAsync(KycCustomers, "kyc.customer-updated.v1", new CustomerUpdatedIntegrationEvent(customerId, "Mallory", "Watchlist", "Pending"));

        await using var context = postgres.CreateContext();
        var checks = await context.Set<ScreeningCheck>().Where(c => c.CustomerId == customerId)
            .OrderByDescending(c => c.ScreenedOnUtc).ToListAsync();
        Assert.Equal(2, checks.Count);
        Assert.Equal(ScreeningStatus.Flagged, checks[0].Status);
    }
}
