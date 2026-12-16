using KYC.Application.UseCases.Customers.DTOs;
using Mehedi.Core.SharedKernel;

namespace KYC.Application.UseCases.Customers.Repositories;

/// <summary>
/// Read-side repository of the customer read model. Lists are read a page at a time
/// (<see cref="IQueryRepository{TQueryModel,TKey}.GetCollectionAsync"/>, ordered by id).
/// </summary>
public interface ICustomerQueryRepository : IQueryRepository<CustomerQueryModel, Guid>;
