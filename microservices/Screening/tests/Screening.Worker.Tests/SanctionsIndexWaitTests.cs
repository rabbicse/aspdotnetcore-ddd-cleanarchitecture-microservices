using System.Net;
using Mehedi.EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.IntegrationEvents.Consumed;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Worker.Tests;

/// <summary>
/// Never a "cleared" because the search did not happen: while the sanctions index is behind the table or down, a
/// customer event fails (the consumer retries it), nothing is stored or published, and the worker is not ready.
/// </summary>
public sealed class SanctionsIndexWaitTests(ScreeningWorkerFactory factory) : IClassFixture<ScreeningWorkerFactory>, IDisposable
{
    public void Dispose()
    {
        factory.Sanctions.Lag = 0;
        factory.Sanctions.Unavailable = false;
    }

    [Fact]
    public async Task A_customer_is_not_screened_while_the_index_is_behind()
    {
        factory.Sanctions.Lag = 1;
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");

        await Assert.ThrowsAsync<SanctionsIndexNotReadyException>(() => DispatchAsync(created));
        Assert.Empty(await ChecksAsync(created.CustomerId));

        factory.Sanctions.Lag = 0;
        await DispatchAsync(created); // the consumer's retry, once the index caught up
        Assert.Equal(ScreeningStatus.Cleared, Assert.Single(await ChecksAsync(created.CustomerId)).Status);
    }

    [Fact]
    public async Task A_customer_is_not_cleared_while_the_index_is_down()
    {
        factory.Sanctions.Unavailable = true;
        var created = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");

        await Assert.ThrowsAsync<SearchUnavailableException>(() => DispatchAsync(created));

        Assert.Empty(await ChecksAsync(created.CustomerId));
    }

    private Task<DispatchOutcome> DispatchAsync(CustomerCreatedIntegrationEvent created)
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "kyc.customers",
            created.CustomerId.ToString(),
            serializer.Serialize(created, created.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = "kyc.customer-created.v1" });
        return factory.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "screening", CancellationToken.None);
    }

    private async Task<List<ScreeningCheck>> ChecksAsync(Guid customerId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<ScreeningCheck>().AsNoTracking()
            .Where(check => check.CustomerId == customerId).ToListAsync();
    }
}

/// <summary>Readiness follows the sanctions index (its own host: no failed dispatches share its SQLite connection).</summary>
public sealed class SanctionsIndexReadinessTests(ScreeningWorkerFactory factory) : IClassFixture<ScreeningWorkerFactory>, IDisposable
{
    public void Dispose() => factory.Sanctions.Lag = 0;

    [Fact]
    public async Task The_worker_is_not_ready_while_the_index_is_behind()
    {
        using var client = factory.CreateClient();
        using (var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }

        factory.Sanctions.Lag = 1;
        using var behind = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, behind.StatusCode);

        // Liveness is about the process only.
        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }
}
