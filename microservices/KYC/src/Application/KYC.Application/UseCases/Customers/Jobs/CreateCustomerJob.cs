using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Customers.Commands;

namespace KYC.Application.UseCases.Customers.Jobs;

/// <summary>Registers a customer in the background (<c>POST /api/customers/async</c>).</summary>
/// <param name="Customer">The details to register.</param>
/// <param name="OwnerId">
/// The user the customer will belong to (the token <c>sub</c> of whoever queued the job), or null with auth off.
/// Stored with the payload because the command never serializes its owner.
/// </param>
[JobKind("customers.create.v1")]
public sealed record CreateCustomerJob(CreateCustomerCommand Customer, string? OwnerId = null);

/// <summary>What a finished <see cref="CreateCustomerJob"/> stores as its result.</summary>
public sealed record CreateCustomerJobResult(Guid CustomerId);
