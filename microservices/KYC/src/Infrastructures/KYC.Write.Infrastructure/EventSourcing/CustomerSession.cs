using KYC.Domain.Aggregates.CustomerAggregate;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// The customers one unit of work (one DI scope) has loaded or added: an identity map, so loading a customer twice
/// gives the same instance, and the list the unit of work stores the changes of.
/// </summary>
public sealed class CustomerSession
{
    private readonly Dictionary<Guid, Customer> _customers = [];

    public IReadOnlyCollection<Customer> Customers => _customers.Values;

    public Customer? Find(Guid id) => _customers.GetValueOrDefault(id);

    public void Track(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        _customers[customer.Id] = customer;
    }
}
