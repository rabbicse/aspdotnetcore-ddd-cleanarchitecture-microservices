using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Screening.Application.Abstractions;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Application.UseCases.Sanctions.Commands;

/// <summary>
/// Adds an entry to the sanctions list (<c>POST /api/sanctions</c>, <c>screening:admin</c>). The entry and the
/// idempotency key are saved in one transaction; Debezium carries the new row to the search index.
/// </summary>
/// <param name="Caller">The token's <c>sub</c> (or "anonymous" with auth off): scopes the idempotency key.</param>
public sealed record CreateSanctionsEntryCommand(
    string FullName,
    IReadOnlyList<string>? Aliases,
    string ListSource,
    string? Program,
    string IdempotencyKey,
    string Caller) : IRequest<Result<IdempotentResponse<SanctionsEntryDto>>>, ISanctionsEntryValues
{
    /// <summary>The scope of the idempotency key.</summary>
    public const string Operation = "sanctions-create";
}

/// <summary>Replaces an entry's names and codes (<c>PUT /api/sanctions/{id}</c>). Repeating it changes nothing.</summary>
public sealed record UpdateSanctionsEntryCommand(
    Guid Id,
    string FullName,
    IReadOnlyList<string>? Aliases,
    string ListSource,
    string? Program) : IRequest<Result<SanctionsEntryDto>>, ISanctionsEntryValues;

/// <summary>Takes an entry off the list (<c>DELETE /api/sanctions/{id}</c>, a soft delete). Repeating it changes nothing.</summary>
public sealed record RemoveSanctionsEntryCommand(Guid Id) : IRequest<Result<SanctionsEntryDto>>;

/// <summary>The rules every entry's names and codes follow, shared by create and update (the domain checks them again).</summary>
internal static class SanctionsEntryRules
{
    public static bool IsListedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > SanctionsEntry.MaxNameLength)
        {
            return false;
        }

        var normalised = ScreenedName.Normalise(name);
        return normalised.Length <= ScreenedName.MaxLength && normalised.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;
    }
}

/// <summary>An entry's names and codes, as create and update receive them.</summary>
public interface ISanctionsEntryValues
{
    string FullName { get; }

    IReadOnlyList<string>? Aliases { get; }

    string ListSource { get; }

    string? Program { get; }
}

/// <summary>The checks shared by create and update.</summary>
public sealed class SanctionsEntryValuesValidator : AbstractValidator<ISanctionsEntryValues>
{
    private const string NameMessage = "'{PropertyName}' needs at least two words (letters or digits) and at most 200 characters.";

    public SanctionsEntryValuesValidator()
    {
        RuleFor(values => values.FullName).Must(SanctionsEntryRules.IsListedName).WithMessage(NameMessage);
        RuleFor(values => values.Aliases)
            .Must(list => list is null || list.Count <= SanctionsEntry.MaxAliases)
            .WithMessage($"At most {SanctionsEntry.MaxAliases} aliases.");
        RuleForEach(values => values.Aliases ?? Array.Empty<string>()).Must(SanctionsEntryRules.IsListedName)
            .WithName("Aliases").WithMessage(NameMessage);
        RuleFor(values => values.ListSource).NotEmpty().MaximumLength(SanctionsEntry.MaxCodeLength);
        RuleFor(values => values.Program).MaximumLength(SanctionsEntry.MaxCodeLength);
    }
}

public sealed class CreateSanctionsEntryCommandValidator : AbstractValidator<CreateSanctionsEntryCommand>
{
    public CreateSanctionsEntryCommandValidator()
    {
        Include(new SanctionsEntryValuesValidator());
        RuleFor(command => command.IdempotencyKey).NotEmpty().MaximumLength(IdempotencyKeys.MaxLength);
        RuleFor(command => command.Caller).NotEmpty();
    }
}

public sealed class UpdateSanctionsEntryCommandValidator : AbstractValidator<UpdateSanctionsEntryCommand>
{
    public UpdateSanctionsEntryCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        Include(new SanctionsEntryValuesValidator());
    }
}

/// <summary>
/// Idempotent create (docs/idempotency.md): the same key and body again returns the first answer (201 and the same
/// entry); the same key with another body is refused (422); a request with the same key still running, or racing this
/// one, is answered 409. The key is scoped by the caller, and expires after 24 hours.
/// </summary>
public sealed partial class CreateSanctionsEntryCommandHandler(
    ISanctionsEntryRepository entries,
    IIdempotencyStore idempotency,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    IOptions<IdempotencyOptions> options,
    ILogger<CreateSanctionsEntryCommandHandler> logger)
    : IRequestHandler<CreateSanctionsEntryCommand, Result<IdempotentResponse<SanctionsEntryDto>>>
{
    public async Task<Result<IdempotentResponse<SanctionsEntryDto>>> Handle(
        CreateSanctionsEntryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var key = IdempotencyKeys.Scope(CreateSanctionsEntryCommand.Operation, request.Caller, request.IdempotencyKey);
        var hash = IdempotencyKeys.Hash(new { request.FullName, Aliases = request.Aliases ?? [], request.ListSource, request.Program });
        var now = clock.GetUtcNow().UtcDateTime;

        var (answer, reusable) = await IdempotencyKeys.CheckAsync<SanctionsEntryDto>(idempotency, key, hash, now, cancellationToken)
            .ConfigureAwait(false);
        if (answer is not null)
        {
            return Result<IdempotentResponse<SanctionsEntryDto>>.Success(answer);
        }

        SanctionsEntry entry;
        try
        {
            entry = SanctionsEntry.Create(
                Guid.CreateVersion7(clock.GetUtcNow()), request.FullName, request.Aliases, request.ListSource, request.Program, now);
        }
        catch (DomainException rejected)
        {
            return Result<IdempotentResponse<SanctionsEntryDto>>.Conflict(rejected.Message);
        }

        entries.Add(entry);
        var body = SanctionsEntryDto.From(entry);
        IdempotencyKeys.Remember(idempotency, reusable, key, hash, entry.Id, 201, body, now, options.Value.KeyLifetime);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IdempotencyKeyConflictException)
        {
            return Result<IdempotentResponse<SanctionsEntryDto>>.Success(
                new IdempotentResponse<SanctionsEntryDto>(IdempotentOutcome.InProgress, 409, null));
        }

        LogAdded(logger, entry.Id, entry.ListSource);
        return Result<IdempotentResponse<SanctionsEntryDto>>.Success(
            new IdempotentResponse<SanctionsEntryDto>(IdempotentOutcome.Created, 201, body));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sanctions entry {EntryId} added (list {ListSource})")]
    private static partial void LogAdded(ILogger logger, Guid entryId, string listSource);
}

/// <summary>
/// Replaces an entry's names and codes. Nothing to change (a repeated <c>PUT</c>) saves nothing and keeps the version.
/// A removed entry cannot be changed (409); a concurrent change of the same entry is 409 too (its version moved).
/// </summary>
public sealed partial class UpdateSanctionsEntryCommandHandler(
    ISanctionsEntryRepository entries,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<UpdateSanctionsEntryCommandHandler> logger) : IRequestHandler<UpdateSanctionsEntryCommand, Result<SanctionsEntryDto>>
{
    public async Task<Result<SanctionsEntryDto>> Handle(UpdateSanctionsEntryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entry = await entries.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return Result<SanctionsEntryDto>.NotFound($"No sanctions entry found by Id: {request.Id}");
        }

        bool changed;
        try
        {
            changed = entry.Update(request.FullName, request.Aliases, request.ListSource, request.Program, clock.GetUtcNow().UtcDateTime);
        }
        catch (DomainException rejected)
        {
            return Result<SanctionsEntryDto>.Conflict(rejected.Message);
        }

        if (changed)
        {
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException)
            {
                return Result<SanctionsEntryDto>.Conflict("The entry was changed by another request. Read it again and retry.");
            }

            LogUpdated(logger, entry.Id, entry.Version);
        }

        return Result<SanctionsEntryDto>.Success(SanctionsEntryDto.From(entry));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sanctions entry {EntryId} updated to version {Version}")]
    private static partial void LogUpdated(ILogger logger, Guid entryId, long version);
}

/// <summary>Removes an entry (soft delete): it stays in the table and the index as inactive and never matches again.</summary>
public sealed partial class RemoveSanctionsEntryCommandHandler(
    ISanctionsEntryRepository entries,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<RemoveSanctionsEntryCommandHandler> logger) : IRequestHandler<RemoveSanctionsEntryCommand, Result<SanctionsEntryDto>>
{
    public async Task<Result<SanctionsEntryDto>> Handle(RemoveSanctionsEntryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entry = await entries.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return Result<SanctionsEntryDto>.NotFound($"No sanctions entry found by Id: {request.Id}");
        }

        if (entry.Remove(clock.GetUtcNow().UtcDateTime))
        {
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConcurrencyConflictException)
            {
                return Result<SanctionsEntryDto>.Conflict("The entry was changed by another request. Retry.");
            }

            LogRemoved(logger, entry.Id);
        }

        return Result<SanctionsEntryDto>.Success(SanctionsEntryDto.From(entry));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sanctions entry {EntryId} removed")]
    private static partial void LogRemoved(ILogger logger, Guid entryId);
}
