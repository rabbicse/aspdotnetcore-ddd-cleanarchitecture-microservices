using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.Commands;
using Screening.Domain.Sanctions;
using Screening.Domain.SeedWork;

namespace Screening.Application.UnitTests;

/// <summary>The admin commands' rules: idempotent create (docs/idempotency.md), repeat-safe update and remove.</summary>
public class SanctionsCommandHandlerTests
{
    private readonly ISanctionsEntryRepository _entries = Substitute.For<ISanctionsEntryRepository>();
    private readonly InMemoryIdempotencyStore _keys = new();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FixedTimeProvider _clock = new();

    private CreateSanctionsEntryCommandHandler Create() => new(
        _entries, _keys, _unitOfWork, _clock, Options.Create(new IdempotencyOptions()),
        NullLogger<CreateSanctionsEntryCommandHandler>.Instance);

    private static CreateSanctionsEntryCommand Command(string fullName = "Anna Watchlist", string key = "key-1", string caller = "user-1") =>
        new(fullName, ["Ann Watchlist"], "DEMO", "DEMO-FICTIONAL", key, caller);

    [Fact]
    public async Task A_new_key_creates_the_entry_and_stores_the_answer_with_it()
    {
        var result = await Create().Handle(Command(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(201, result.Value.StatusCode);
        Assert.Equal("Anna Watchlist", result.Value.Body!.FullName);
        _entries.Received(1).Add(Arg.Is<SanctionsEntry>(entry => entry.Id == result.Value.Body.Id));
        var stored = Assert.Single(_keys.Records.Values);
        Assert.Equal($"{CreateSanctionsEntryCommand.Operation}:user-1:key-1", stored.Key);
        Assert.Equal(201, stored.StatusCode);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_same_key_and_body_replays_the_first_answer_and_changes_nothing()
    {
        var first = await Create().Handle(Command(), CancellationToken.None);
        _entries.ClearReceivedCalls();
        _unitOfWork.ClearReceivedCalls();

        var again = await Create().Handle(Command(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Replayed, again.Value.Outcome);
        Assert.Equal(201, again.Value.StatusCode);
        Assert.Equal(first.Value.Body!.Id, again.Value.Body!.Id);
        _entries.DidNotReceive().Add(Arg.Any<SanctionsEntry>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_refused()
    {
        await Create().Handle(Command(), CancellationToken.None);

        var other = await Create().Handle(Command("Other Person"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.KeyReused, other.Value.Outcome);
        Assert.Equal(422, other.Value.StatusCode);
    }

    [Fact]
    public async Task Another_caller_with_the_same_key_gets_its_own_entry()
    {
        var mine = await Create().Handle(Command(caller: "user-1"), CancellationToken.None);
        var theirs = await Create().Handle(Command(caller: "user-2"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, theirs.Value.Outcome);
        Assert.NotEqual(mine.Value.Body!.Id, theirs.Value.Body!.Id);
    }

    [Fact]
    public async Task A_key_still_in_flight_is_answered_in_progress()
    {
        var key = IdempotencyKeys.Scope(CreateSanctionsEntryCommand.Operation, "user-1", "key-1");
        var hash = IdempotencyKeys.Hash(new
        {
            FullName = "Anna Watchlist", Aliases = (IReadOnlyList<string>)["Ann Watchlist"], ListSource = "DEMO", Program = (string?)"DEMO-FICTIONAL",
        });
        _keys.Add(IdempotencyRecord.InFlight(key, hash, _clock.GetUtcNow().UtcDateTime, TimeSpan.FromHours(24)));

        var result = await Create().Handle(Command(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.InProgress, result.Value.Outcome);
        Assert.Equal(409, result.Value.StatusCode);
        _entries.DidNotReceive().Add(Arg.Any<SanctionsEntry>());
    }

    [Fact]
    public async Task Losing_a_race_on_the_key_is_answered_in_progress()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new IdempotencyKeyConflictException("raced"));

        var result = await Create().Handle(Command(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.InProgress, result.Value.Outcome);
        Assert.Equal(409, result.Value.StatusCode);
    }

    [Fact]
    public async Task An_expired_key_starts_a_new_request()
    {
        var first = await Create().Handle(Command(), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(24));

        var later = await Create().Handle(Command(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, later.Value.Outcome);
        Assert.NotEqual(first.Value.Body!.Id, later.Value.Body!.Id);
        Assert.Single(_keys.Records);
    }

    [Fact]
    public async Task An_update_with_the_same_values_saves_nothing()
    {
        var entry = SanctionsEntry.Create(Guid.NewGuid(), "Anna Watchlist", [], "DEMO", null, _clock.GetUtcNow().UtcDateTime);
        _entries.FindAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        var handler = new UpdateSanctionsEntryCommandHandler(_entries, _unitOfWork, _clock, NullLogger<UpdateSanctionsEntryCommandHandler>.Instance);

        var same = await handler.Handle(new UpdateSanctionsEntryCommand(entry.Id, "Anna Watchlist", [], "DEMO", null), CancellationToken.None);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        var changed = await handler.Handle(new UpdateSanctionsEntryCommand(entry.Id, "Anna Watchlist", ["Ann Watchlist"], "DEMO", null), CancellationToken.None);

        Assert.Equal(1, same.Value.Version);
        Assert.Equal(2, changed.Value.Version);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_concurrent_update_is_a_conflict()
    {
        var entry = SanctionsEntry.Create(Guid.NewGuid(), "Anna Watchlist", [], "DEMO", null, _clock.GetUtcNow().UtcDateTime);
        _entries.FindAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns<bool>(_ => throw new ConcurrencyConflictException());
        var handler = new UpdateSanctionsEntryCommandHandler(_entries, _unitOfWork, _clock, NullLogger<UpdateSanctionsEntryCommandHandler>.Instance);

        var result = await handler.Handle(new UpdateSanctionsEntryCommand(entry.Id, "Anna Other", [], "DEMO", null), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task Removing_twice_saves_once_and_a_missing_entry_is_not_found()
    {
        var entry = SanctionsEntry.Create(Guid.NewGuid(), "Anna Watchlist", [], "DEMO", null, _clock.GetUtcNow().UtcDateTime);
        _entries.FindAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        var handler = new RemoveSanctionsEntryCommandHandler(_entries, _unitOfWork, _clock, NullLogger<RemoveSanctionsEntryCommandHandler>.Instance);

        await handler.Handle(new RemoveSanctionsEntryCommand(entry.Id), CancellationToken.None);
        var again = await handler.Handle(new RemoveSanctionsEntryCommand(entry.Id), CancellationToken.None);
        var missing = await handler.Handle(new RemoveSanctionsEntryCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.False(again.Value.IsActive);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        Assert.Equal(ResultStatus.NotFound, missing.Status);
    }

    [Theory]
    [InlineData("Anna")]
    [InlineData("")]
    public void The_validator_refuses_a_one_word_name(string fullName)
    {
        var result = new CreateSanctionsEntryCommandValidator().Validate(Command(fullName));

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("Anna Watchlist")]
    [InlineData("  Ánna  Watch-List ")]
    [InlineData("Anna")]
    [InlineData("  ")]
    [InlineData("!!! ???")]
    public void The_validator_asks_the_domain_whether_a_name_can_be_listed(string fullName)
    {
        var valid = new CreateSanctionsEntryCommandValidator().Validate(Command(fullName)).IsValid;

        Assert.Equal(SanctionsEntry.IsListedName(fullName), valid);
    }

    [Fact]
    public void The_validator_refuses_a_one_word_alias_and_a_missing_key()
    {
        var command = new CreateSanctionsEntryCommand("Anna Watchlist", ["Ann"], "DEMO", null, "", "user-1");

        var result = new CreateSanctionsEntryCommandValidator().Validate(command);

        Assert.Contains(result.Errors, error => error.PropertyName.StartsWith("Aliases", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.PropertyName == nameof(CreateSanctionsEntryCommand.IdempotencyKey));
    }

    /// <summary>The idempotency_keys table in memory (no expiry deletion needed here).</summary>
    private sealed class InMemoryIdempotencyStore : IIdempotencyStore
    {
        public Dictionary<string, IdempotencyRecord> Records { get; } = [];

        public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Records.GetValueOrDefault(key));

        public void Add(IdempotencyRecord record) => Records.Add(record.Key, record);

        public Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
