using Accounting.Application.Abstractions;
using Accounting.Application.UseCases.Reports;
using Accounting.Domain.Journal;
using Accounting.Domain.SeedWork;
using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace Accounting.Application.UseCases.Journal;

/// <summary>
/// An operator corrects an entry by reversing it: a new entry with the sides swapped, effective now. Idempotent by
/// state: an entry is reversed at most once, and asking again answers with the existing reversal.
/// </summary>
/// <param name="RequestedBy">The operator's subject (token <c>sub</c>), or <c>anonymous</c> with auth off.</param>
public sealed record ReverseEntryCommand(Guid EntryId, string Reason, string RequestedBy) : IRequest<Result<ReverseEntryResult>>;

/// <param name="Created"><see langword="false"/> when the entry had been reversed already.</param>
public sealed record ReverseEntryResult(JournalEntryDto Reversal, bool Created);

public sealed class ReverseEntryCommandValidator : AbstractValidator<ReverseEntryCommand>
{
    public ReverseEntryCommandValidator()
    {
        RuleFor(command => command.EntryId).NotEmpty();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(JournalEntry.MaxDescriptionLength);
        RuleFor(command => command.RequestedBy).NotEmpty().MaximumLength(JournalEntry.MaxNameLength);
    }
}

public sealed partial class ReverseEntryCommandHandler(
    IJournalRepository journal,
    IAccountingQueries queries,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<ReverseEntryCommandHandler> logger) : IRequestHandler<ReverseEntryCommand, Result<ReverseEntryResult>>
{
    public async Task<Result<ReverseEntryResult>> Handle(ReverseEntryCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var original = await journal.FindAsync(request.EntryId, cancellationToken).ConfigureAwait(false);
        if (original is null)
        {
            return Result<ReverseEntryResult>.NotFound($"No journal entry {request.EntryId}.");
        }

        if (await ExistingAsync(original.Id, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return Result<ReverseEntryResult>.Success(new ReverseEntryResult(existing, Created: false));
        }

        JournalEntry reversal;
        try
        {
            reversal = original.Reverse(request.Reason, request.RequestedBy, clock.GetUtcNow().UtcDateTime);
        }
        catch (DomainException exception)
        {
            return Result<ReverseEntryResult>.Conflict(exception.Message);
        }

        journal.Add(reversal);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DuplicateEntryException)
        {
            // Another operator reversed it at the same moment: theirs stands.
            if (await ExistingAsync(original.Id, cancellationToken).ConfigureAwait(false) is { } winner)
            {
                return Result<ReverseEntryResult>.Success(new ReverseEntryResult(winner, Created: false));
            }

            throw;
        }

        LogReversed(logger, original.Id, reversal.Id, request.RequestedBy);
        var created = await queries.GetEntryAsync(reversal.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Reversal {reversal.Id} was saved but cannot be read.");
        return Result<ReverseEntryResult>.Success(new ReverseEntryResult(created, Created: true));
    }

    private Task<JournalEntryDto?> ExistingAsync(Guid originalId, CancellationToken cancellationToken) =>
        queries.GetEntryAsync(JournalEntry.IdFor(EntryKind.Reversal, originalId), cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Entry {EntryId} reversed by {ReversalId} (operator {Operator})")]
    private static partial void LogReversed(ILogger logger, Guid entryId, Guid reversalId, string @operator);
}
