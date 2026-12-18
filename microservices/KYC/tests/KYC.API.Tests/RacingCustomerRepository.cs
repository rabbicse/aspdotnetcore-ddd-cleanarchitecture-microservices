using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.API.Tests;

/// <summary>
/// The real repository, with a seam for <see cref="KycApiFactory.SimulateConcurrentRegistrationOnNextOwnerCheck"/>:
/// when <paramref name="race"/> says so, another registration of the owner is saved (in a scope of its own) right
/// after the owner check saw nothing.
/// </summary>
public sealed class RacingCustomerRepository(
    ICustomerRepository inner, IServiceScopeFactory scopes, Func<bool> race) : ICustomerRepository
{
    public Task AddAsync(Customer customer, CancellationToken cancellationToken = default) =>
        inner.AddAsync(customer, cancellationToken);

    public Task<Customer?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        inner.GetByIdAsync(id, cancellationToken);

    public Task<Customer?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken = default) =>
        inner.GetByIdIncludingDeletedAsync(id, cancellationToken);

    public async Task<bool> ExistsForOwnerAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        var exists = await inner.ExistsForOwnerAsync(ownerId, cancellationToken);
        if (!exists && race())
        {
            await using var scope = scopes.CreateAsyncScope();
            var other = Customer.Register(PersonName.Create("Other", "Request"),
                DateOfBirth.Create(new DateOnly(1990, 1, 1), TimeProvider.System), null, TimeProvider.System, ownerId);
            await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(other, cancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
        }

        return exists;
    }
}
