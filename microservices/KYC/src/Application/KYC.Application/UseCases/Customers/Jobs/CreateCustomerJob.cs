using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Customers.Commands;

namespace KYC.Application.UseCases.Customers.Jobs;

/// <summary>Registers a customer in the background (<c>POST /api/customers/async</c>).</summary>
[JobKind("customers.create.v1")]
public sealed record CreateCustomerJob(CreateCustomerCommand Customer);

/// <summary>What a finished <see cref="CreateCustomerJob"/> stores as its result.</summary>
public sealed record CreateCustomerJobResult(Guid CustomerId);
