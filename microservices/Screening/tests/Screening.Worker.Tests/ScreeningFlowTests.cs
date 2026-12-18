using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.IntegrationEvents.Consumed;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Worker.Tests;

/// <summary>
/// The worker's real pipeline (dispatcher → inbox → consumer → mediator → aggregate → unit of work → outbox) on SQLite:
/// what a message on <c>kyc.customers</c> or <c>screening.requests</c> leaves behind.
/// </summary>
public class ScreeningFlowTests(ScreeningWorkerFactory factory) : IClassFixture<ScreeningWorkerFactory>
{
    private const string Consumer = "screening";

    [Fact]
    public async Task A_new_customer_with_a_clean_name_is_cleared()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");

        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);

        var check = Assert.Single(await ChecksAsync(c => c.CustomerId == created.CustomerId));
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        Assert.Equal(created.EventId, check.SourceEventId);

        var message = Assert.Single(await OutboxAsync(created.CustomerId.ToString()));
        Assert.Equal("screening.results", message.Topic);
        Assert.Equal("screening.customer-cleared.v1", message.EventName);
        Assert.Contains($"\"screeningId\":\"{check.Id}\"", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_customer_on_the_sanctions_list_is_flagged_without_the_name_leaving_the_service()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Ivan", "Sanctioned", "Pending");

        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);

        var check = Assert.Single(await ChecksAsync(c => c.CustomerId == created.CustomerId));
        Assert.Equal(ScreeningStatus.Flagged, check.Status);
        Assert.Equal("ivan sanctioned", check.ScreenedName);

        var message = Assert.Single(await OutboxAsync(created.CustomerId.ToString()));
        Assert.Equal("screening.customer-flagged.v1", message.EventName);
        Assert.Contains("\"reasonCode\":\"sanctions-match\"", message.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("ivan", message.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sanctioned", message.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_updated_customer_is_screened_again()
    {
        var customerId = Guid.NewGuid();
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(customerId, "Olga", "Embargo", "Pending"));
        await DispatchAsync("kyc.customers", "kyc.customer-updated.v1", new CustomerUpdatedIntegrationEvent(customerId, "Olga", "Rahman", "Pending"));

        var checks = await ChecksAsync(c => c.CustomerId == customerId);
        Assert.Equal(2, checks.Count);
        Assert.Contains(checks, c => c.Status == ScreeningStatus.Flagged);
        Assert.Contains(checks, c => c.Status == ScreeningStatus.Cleared);
        Assert.Equal(
            ["screening.customer-cleared.v1", "screening.customer-flagged.v1"],
            (await OutboxAsync(customerId.ToString())).Select(m => m.EventName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_redelivered_customer_event_is_handled_once()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Boris", "Blacklist", "Pending");

        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);

        Assert.Single(await ChecksAsync(c => c.CustomerId == created.CustomerId));
        Assert.Single(await OutboxAsync(created.CustomerId.ToString()));
    }

    [Fact]
    public async Task A_transfer_to_a_customer_flagged_at_onboarding_is_flagged()
    {
        var recipient = Guid.NewGuid();
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(recipient, "Mallory", "Watchlist", "Pending"));
        var request = TransferRequest(amount: 10_000, recipient: recipient);

        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request);

        var message = Assert.Single(await OutboxAsync(request.TransferId.ToString()));
        Assert.Equal("screening.transfer-flagged.v1", message.EventName);
        Assert.Contains("\"reasonCode\":\"recipient-flagged\"", message.Payload, StringComparison.Ordinal);
        Assert.Contains($"\"transferId\":\"{request.TransferId}\"", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transfer_over_the_limit_is_flagged()
    {
        var request = TransferRequest(amount: 5_000_001);

        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request);

        var message = Assert.Single(await OutboxAsync(request.TransferId.ToString()));
        Assert.Equal("screening.transfer-flagged.v1", message.EventName);
        Assert.Contains("\"reasonCode\":\"amount-over-limit\"", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transfer_between_clean_customers_is_cleared_and_screened_only_once()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(sender, "Rahim", "Uddin", "Pending"));
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", new CustomerCreatedIntegrationEvent(recipient, "Karim", "Ahmed", "Pending"));
        var request = TransferRequest(amount: 5_000_000, sender: sender, recipient: recipient);

        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request);
        // Wallet asks again under a new event id before the first answer went out: the finished check stands and the
        // waiting result is the answer to both.
        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request with { EventId = Guid.CreateVersion7() });

        var check = Assert.Single(await ChecksAsync(c => c.TransferId == request.TransferId));
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        var message = Assert.Single(await OutboxAsync(request.TransferId.ToString()));
        Assert.Equal("screening.transfer-cleared.v1", message.EventName);
        Assert.Equal(check.Id, message.Id);
    }

    [Fact]
    public async Task A_transfer_asked_about_again_after_its_answer_went_out_gets_the_same_answer_again()
    {
        var request = TransferRequest(amount: 5_000_001);
        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request);
        await MarkPublishedAsync(request.TransferId.ToString());

        // Wallet lost the answer and asks again under a new event id.
        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request with { EventId = Guid.CreateVersion7() });

        var check = Assert.Single(await ChecksAsync(c => c.TransferId == request.TransferId));
        var message = Assert.Single(await OutboxAsync(request.TransferId.ToString()));
        Assert.Equal(check.Id, message.Id); // the same event id, so a requester that has it drops the copy
        Assert.Null(message.PublishedOnUtc); // queued again for the relay
        Assert.Equal("screening.transfer-flagged.v1", message.EventName);
        Assert.Contains("\"reasonCode\":\"amount-over-limit\"", message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_customer_change_published_twice_is_screened_once()
    {
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Boris", "Blacklist", "Pending");

        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);
        // KYC staged the same change twice: same details version (occurred-on), another event id.
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created with { EventId = Guid.CreateVersion7() });

        Assert.Single(await ChecksAsync(c => c.CustomerId == created.CustomerId));
        Assert.Single(await OutboxAsync(created.CustomerId.ToString()));
    }

    [Fact]
    public async Task An_older_customer_event_arriving_after_a_newer_one_publishes_no_contradicting_result()
    {
        var customerId = Guid.NewGuid();
        var at = DateTime.UtcNow;
        var created = new CustomerCreatedIntegrationEvent(customerId, "Ivan", "Sanctioned", "Pending") { OccurredOnUtc = at };
        var updated = new CustomerUpdatedIntegrationEvent(customerId, "Ivan", "Rahman", "Pending") { OccurredOnUtc = at.AddSeconds(2) };

        await DispatchAsync("kyc.customers", "kyc.customer-updated.v1", updated);
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", created);

        var check = Assert.Single(await ChecksAsync(c => c.CustomerId == customerId));
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        Assert.Equal(updated.EventId, check.SourceEventId);
        var message = Assert.Single(await OutboxAsync(customerId.ToString()));
        Assert.Equal("screening.customer-cleared.v1", message.EventName);
    }

    [Fact]
    public async Task A_deleted_customer_loses_every_stored_name_at_once_and_keeps_the_outcome()
    {
        var customerId = Guid.NewGuid();
        var at = DateTime.UtcNow;
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1",
            new CustomerCreatedIntegrationEvent(customerId, "Ivan", "Sanctioned", "Pending") { OccurredOnUtc = at });
        await DispatchAsync("kyc.customers", "kyc.customer-updated.v1",
            new CustomerUpdatedIntegrationEvent(customerId, "Ivan", "Rahman", "Pending") { OccurredOnUtc = at.AddSeconds(1) });
        var other = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");
        await DispatchAsync("kyc.customers", "kyc.customer-created.v1", other);
        var resultsBefore = (await OutboxAsync(customerId.ToString())).Count;

        var deleted = new CustomerDeletedIntegrationEvent(customerId);
        await DispatchAsync("kyc.customers", "kyc.customer-deleted.v1", deleted);

        var checks = await ChecksAsync(c => c.CustomerId == customerId);
        Assert.Equal(2, checks.Count);
        Assert.All(checks, check =>
        {
            Assert.Null(check.ScreenedName);
            Assert.NotNull(check.NameErasedOnUtc);
        });
        Assert.Contains(checks, c => c.Status == ScreeningStatus.Flagged);
        // Another customer's name is untouched, and the erasure publishes nothing.
        Assert.Equal("rahim uddin", Assert.Single(await ChecksAsync(c => c.CustomerId == other.CustomerId)).ScreenedName);
        Assert.Equal(resultsBefore, (await OutboxAsync(customerId.ToString())).Count);

        // Behind the inbox: the deletion is recorded once.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<InboxMessage>()
                .AnyAsync(m => m.EventId == deleted.EventId));
        }

        // A redelivery, and the same deletion under another event id, change nothing (idempotent by state).
        var erasedOn = checks.Select(c => c.NameErasedOnUtc).ToList();
        await DispatchAsync("kyc.customers", "kyc.customer-deleted.v1", deleted);
        await DispatchAsync("kyc.customers", "kyc.customer-deleted.v1", deleted with { EventId = Guid.CreateVersion7() });
        Assert.Equal(erasedOn, (await ChecksAsync(c => c.CustomerId == customerId)).Select(c => c.NameErasedOnUtc).ToList());
    }

    [Fact]
    public async Task Deleting_a_customer_screening_never_saw_is_handled()
    {
        await DispatchAsync("kyc.customers", "kyc.customer-deleted.v1", new CustomerDeletedIntegrationEvent(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_bad_request_fails_so_the_consumer_retries_and_dead_letters_it()
    {
        var request = TransferRequest(amount: 100) with { Currency = "USD" };

        await Assert.ThrowsAnyAsync<Exception>(() =>
            DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request));

        Assert.Empty(await ChecksAsync(c => c.TransferId == request.TransferId));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<InboxMessage>()
            .AnyAsync(m => m.EventId == request.EventId));
    }

    private static TransferScreeningRequestedIntegrationEvent TransferRequest(long amount, Guid? sender = null, Guid? recipient = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), sender ?? Guid.NewGuid(), Guid.NewGuid(), recipient ?? Guid.NewGuid(), amount, "BDT");

    private async Task DispatchAsync(string topic, string eventName, IntegrationEvent @event)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            Guid.NewGuid().ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });

        var outcome = await factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, Consumer, CancellationToken.None);
        Assert.Equal(DispatchOutcome.Handled, outcome);
    }

    private async Task<List<ScreeningCheck>> ChecksAsync(System.Linq.Expressions.Expression<Func<ScreeningCheck, bool>> predicate)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<ScreeningCheck>()
            .AsNoTracking().Where(predicate).ToListAsync();
    }

    private async Task MarkPublishedAsync(string key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
        foreach (var message in await dbContext.Set<OutboxMessage>().Where(m => m.Key == key).ToListAsync())
        {
            message.PublishedOnUtc = DateTime.UtcNow;
            message.Attempts = 1;
        }

        await dbContext.SaveChangesAsync();
    }

    private async Task<List<OutboxMessage>> OutboxAsync(string key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>()
            .AsNoTracking().Where(m => m.Key == key).ToListAsync();
    }
}
