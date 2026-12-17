using System.Text.Json.Serialization;
using KYC.Application.UseCases.Customers.DTOs;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>Registers a new customer, pending verification.</summary>
public class CreateCustomerCommand : CustomerDetailsCommand, IRequest<Result<CreatedCustomerResponse>>
{
    /// <summary>
    /// The user the customer will belong to. Never read from the request body: the handler takes the caller's token
    /// <c>sub</c>; a background job sets the owner it recorded when it was queued.
    /// </summary>
    [JsonIgnore]
    public string? OwnerId { get; set; }
}
