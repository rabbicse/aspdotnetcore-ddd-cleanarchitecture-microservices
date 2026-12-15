using KYC.Application.Abstractions;
using KYC.EventDriven.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.MsSql.Infrastructure.Outbox;

/// <summary>
/// Stages integration events in the <typeparamref name="TDbContext"/>. They are saved by the same
/// <c>SaveChanges</c> (and so the same transaction) as the business data.
/// </summary>
public sealed class EfOutbox<TDbContext>(TDbContext dbContext, IntegrationEventRegistry registry) : IIntegrationEventOutbox
    where TDbContext : DbContext
{
    public void Add(IntegrationEvent integrationEvent) =>
        dbContext.Set<OutboxMessage>().Add(OutboxMessage.From(integrationEvent, registry));
}
