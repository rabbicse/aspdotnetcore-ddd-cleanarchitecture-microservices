using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Payout.Application.Abstractions;
using Payout.Application.IntegrationEvents;
using Payout.Infrastructure.Persistence;

namespace Payout.Infrastructure.UnitTests;

public class UnitOfWorkTests
{
    [Fact]
    public async Task A_mapped_domain_event_is_staged_in_the_outbox_with_the_change()
    {
        var id = Guid.NewGuid();
        var mapper = Substitute.For<IIntegrationEventMapper>();
        mapper.Map(Arg.Any<TestAggregateCreated>()).Returns(new OutgoingIntegrationEvent(
            PayoutTopics.Results, id.ToString(), new PayoutSucceededIntegrationEvent(Guid.NewGuid(), id, 1, "BANK-REF-1")));
        await using var store = new TestWriteStore(mapper);

        var aggregate = TestAggregate.Create(id);
        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Add(aggregate);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());

            var message = Assert.Single(await dbContext.Set<OutboxMessage>().ToListAsync());
            Assert.Equal(PayoutTopics.Results, message.Topic);
            Assert.Equal(id.ToString(), message.Key);
            Assert.Equal("payout.succeeded.v1", message.EventName);
            Assert.Contains($"\"withdrawalId\":\"{id}\"", message.Payload, StringComparison.Ordinal);
            Assert.Null(message.PublishedOnUtc);
        }

        Assert.Empty(aggregate.DomainEvents); // cleared after the commit
    }

    [Fact]
    public async Task A_domain_event_the_mapper_keeps_internal_stages_nothing()
    {
        await using var store = new TestWriteStore(new PayoutIntegrationEventMapper());

        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<PayoutDbContext>().Add(TestAggregate.Create(Guid.NewGuid()));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());
            Assert.Empty(await dbContext.Set<OutboxMessage>().ToListAsync());
        }
    }
}
