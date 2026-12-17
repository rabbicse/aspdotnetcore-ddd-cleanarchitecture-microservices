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
        // Wallet asks again under a new event id: the finished check stands, nothing more is published.
        await DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1", request with { EventId = Guid.CreateVersion7() });

        var check = Assert.Single(await ChecksAsync(c => c.TransferId == request.TransferId));
        Assert.Equal(ScreeningStatus.Cleared, check.Status);
        var message = Assert.Single(await OutboxAsync(request.TransferId.ToString()));
        Assert.Equal("screening.transfer-cleared.v1", message.EventName);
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

    private async Task<List<OutboxMessage>> OutboxAsync(string key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>()
            .AsNoTracking().Where(m => m.Key == key).ToListAsync();
    }
}
