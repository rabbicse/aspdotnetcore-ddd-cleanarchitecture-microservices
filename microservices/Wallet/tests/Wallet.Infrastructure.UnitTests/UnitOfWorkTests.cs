using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.UnitTests;

public class UnitOfWorkTests
{
    [Fact]
    public async Task A_mapped_domain_event_is_staged_in_the_outbox_with_the_change()
    {
        var walletId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var mapper = Substitute.For<IIntegrationEventMapper>();
        mapper.Map(Arg.Any<TestAggregateCreated>()).Returns(new OutgoingIntegrationEvent(
            WalletTopics.WalletEvents, walletId.ToString(), new WalletOpenedIntegrationEvent(walletId, customerId, "BDT")));
        await using var store = new TestWriteStore(mapper);

        var aggregate = TestAggregate.Create(walletId);
        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<WalletDbContext>().Add(aggregate);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());

            var message = Assert.Single(await dbContext.Set<OutboxMessage>().ToListAsync());
            Assert.Equal("wallet.events", message.Topic);
            Assert.Equal(walletId.ToString(), message.Key);
            Assert.Equal("wallet.opened.v1", message.EventName);
            Assert.Contains($"\"walletId\":\"{walletId}\"", message.Payload, StringComparison.Ordinal);
            Assert.Null(message.PublishedOnUtc);
        }

        Assert.Empty(aggregate.DomainEvents); // cleared after the commit
    }

    [Fact]
    public async Task A_domain_event_the_mapper_keeps_internal_stages_nothing()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());

        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<WalletDbContext>().Add(TestAggregate.Create(Guid.NewGuid()));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
            Assert.Equal(1, await dbContext.Set<TestAggregate>().CountAsync());
            Assert.Empty(await dbContext.Set<OutboxMessage>().ToListAsync());
        }
    }
}
