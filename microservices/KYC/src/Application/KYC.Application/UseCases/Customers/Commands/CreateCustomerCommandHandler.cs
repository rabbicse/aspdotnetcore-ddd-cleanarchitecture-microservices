using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Microsoft.Extensions.Logging;

namespace KYC.Application.UseCases.Customers.Commands;

/// <summary>
/// Creates a customer: appends its registration to a new stream <c>customer-{id}</c> (ADR 0006). The integration event
/// is published from the stream, and KYC.Worker projects it into the read models.
/// </summary>
/// <remarks>
/// <para>Input is validated by <see cref="Behaviors.ValidationBehavior{TRequest, TResponse}"/> before this handler runs.</para>
/// <para>The customer belongs to <see cref="CreateCustomerCommand.OwnerId"/> or, when that is not set, to the caller
/// (the token's <c>sub</c>; nobody with auth off). A user has at most one customer record: registering a second one
/// while the first is not deleted is a conflict (409). The repository check gives the usual answer; the store's owner
/// reservation decides a race (two registrations by one user with different keys, or the sync and <c>/async</c> paths,
/// at the same moment): the loser's save throws <see cref="OwnerAlreadyHasCustomerException"/>, nothing of it is
/// stored, and it gets the same 409.</para>
/// <para>With an idempotency key (scoped by the owner), the earlier answer is looked up first, so a retry of a
/// registration that succeeded gets its 201 again instead of the "already have one" conflict. The customer id is
/// derived from the key, and the answer is stored with the registration (in its event's metadata): a request with the
/// same key at the same moment hits the same, already created stream, and is a 409 with nothing saved. A key that has
/// expired no longer derives the id.</para>
/// </remarks>
public sealed class CreateCustomerCommandHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    IIdempotencyStore idempotency,
    ILogger<CreateCustomerCommandHandler> logger,
    TimeProvider timeProvider,
    ICurrentCaller caller)
    : IRequestHandler<CreateCustomerCommand, Result<IdempotentResponse<CreatedCustomerResponse>>>
{
    /// <summary>The 409's detail when the owner already has a customer that is not deleted.</summary>
    public const string AlreadyHasCustomer =
        "You already have a customer record; update it instead (GET /api/customers/me finds it).";

    public async Task<Result<IdempotentResponse<CreatedCustomerResponse>>> Handle(
        CreateCustomerCommand request,
        CancellationToken cancellationToken)
    {
        var ownerId = request.OwnerId ?? caller.UserId;

        var key = IdempotencyKeys.For(
            CreateCustomerCommand.Operation, ownerId, request.IdempotencyKey, request.CanonicalRequest());
        var keyedId = key is null ? (Guid?)null : IdempotencyKeys.DeriveId(key, CreateCustomerCommand.Operation);
        var earlier = await IdempotencyKeys.FindAsync<CreatedCustomerResponse>(
            idempotency, key, cancellationToken, recoverFrom: keyedId);
        if (earlier is not null)
        {
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Success(earlier);
        }

        // The key's stream exists but has no live record of it: the key expired (it no longer answers), so this is a
        // new registration under a new id.
        if (keyedId is { } derived && await repository.GetByIdIncludingDeletedAsync(derived, cancellationToken) is not null)
        {
            keyedId = null;
        }

        if (ownerId is not null && await repository.ExistsForOwnerAsync(ownerId, cancellationToken))
        {
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Conflict(AlreadyHasCustomer);
        }

        // Registering raises CustomerCreatedDomainEvent; the unit of work appends it to the customer's new stream.
        var customer = Customer.Register(
            request.ToName(), request.ToDateOfBirth(timeProvider), request.ToAddress(), timeProvider, ownerId, keyedId);

        await repository.AddAsync(customer, cancellationToken);

        var response = new CreatedCustomerResponse(customer.Id);
        IdempotencyKeys.Remember(idempotency, key, 201, response, timeProvider.GetUtcNow().UtcDateTime);

        bool saved;
        try
        {
            saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (IdempotencyKeyInUseException)
        {
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Conflict(IdempotencyMessages.InUse);
        }
        catch (OwnerAlreadyHasCustomerException)
        {
            // Another registration of this user committed between the check above and this save.
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Conflict(AlreadyHasCustomer);
        }
        catch (ConcurrencyConflictException conflict)
        {
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Conflict(conflict.Message);
        }

        if (!saved)
        {
            logger.LogError("Customer {CustomerId} could not be saved.", customer.Id);
            return Result<IdempotentResponse<CreatedCustomerResponse>>.Error("The customer could not be saved.");
        }

        return Result<IdempotentResponse<CreatedCustomerResponse>>.Success(
            IdempotentResponse.Created(response), "Successfully registered!");
    }
}
