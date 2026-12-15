using KYC.Application.UseCases.Customers.DTOs;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>Registers a new customer, pending verification.</summary>
public class CreateCustomerCommand : CustomerDetailsCommand, IRequest<Result<CreatedCustomerResponse>>;
