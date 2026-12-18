using System.Text.Json.Serialization;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.DTOs;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>Registers a new customer, pending verification.</summary>
/// <remarks>
/// With an <see cref="IdempotencyKey"/> the answer is stored with the registration (atomically, in its event): the same key
/// and details again return it (<see cref="IdempotentOutcome.Replayed"/>) and register nobody; the same key with other
/// details is refused (<see cref="IdempotentOutcome.KeyReused"/>, HTTP 422).
/// </remarks>
public class CreateCustomerCommand : CustomerDetailsCommand, IRequest<Result<IdempotentResponse<CreatedCustomerResponse>>>
{
    /// <summary>The scope of a registration's idempotency key.</summary>
    public const string Operation = "customers.create";

    /// <summary>
    /// The user the customer will belong to. Never read from the request body: the handler takes the caller's token
    /// <c>sub</c>; a background job sets the owner it recorded when it was queued.
    /// </summary>
    [JsonIgnore]
    public string? OwnerId { get; set; }

    /// <summary>
    /// The <c>Idempotency-Key</c> header (1 to 200 characters), or null. Never read from the body. A background job
    /// sets <c>job:{jobId}</c>, so a job that runs twice registers the customer once.
    /// </summary>
    [JsonIgnore]
    public string? IdempotencyKey { get; set; }

    /// <summary>What makes two registrations "the same request" for an idempotency key.</summary>
    internal object CanonicalRequest() => new
    {
        FirstName,
        LastName,
        Dob = DateOnly.FromDateTime(Dob),
        CustomerAddress,
    };
}
