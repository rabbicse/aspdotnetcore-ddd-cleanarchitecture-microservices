using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Screening.Application.Abstractions;
using Screening.Application.IntegrationEvents;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

public class UnitOfWorkTests
{
    [Fact]
    public async Task A_mapped_domain_event_is_staged_in_the_outbox_with_the_change()
    {
        var id = Guid.NewGuid();
        var mapper = Substitute.For<IIntegrationEventMapper>();
        mapper.Map(Arg.Any<TestAggregateCreated>()).Returns(new OutgoingIntegrationEvent(
            ScreeningTopics.Results, id.ToString(), new CustomerClearedIntegrationEvent(Guid.NewGuid(), id)));
        await using var store = new TestWriteStore(mapper);

        var aggregate = TestAggregate.Create(id);
        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Add(aggregate);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());

            var message = Assert.Single(await dbContext.Set<OutboxMessage>().ToListAsync());
            Assert.Equal(ScreeningTopics.Results, message.Topic);
            Assert.Equal(id.ToString(), message.Key);
            Assert.Equal("screening.customer-cleared.v1", message.EventName);
            Assert.Contains($"\"customerId\":\"{id}\"", message.Payload, StringComparison.Ordinal);
            Assert.Null(message.PublishedOnUtc);
        }

        Assert.Empty(aggregate.DomainEvents); // cleared after the commit
    }

    [Fact]
    public async Task A_domain_event_the_mapper_keeps_internal_stages_nothing()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());

        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Add(TestAggregate.Create(Guid.NewGuid()));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());
            Assert.Empty(await dbContext.Set<OutboxMessage>().ToListAsync());
        }
    }
}
