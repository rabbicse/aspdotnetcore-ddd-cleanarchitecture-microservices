using Mehedi.Core.SharedKernel;
using NSubstitute;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Queries;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.Commands;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.ScreeningChecks.Events;

namespace Screening.Application.UnitTests;

public class ScreenCustomerCommandHandlerTests
{
    private readonly IScreeningCheckRepository _checks = Substitute.For<IScreeningCheckRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FixedTimeProvider _clock = new();
    private readonly ListLogger<ScreenCustomerCommandHandler> _logger = new();

    private readonly ISanctionsEntryRepository _entries = Substitute.For<ISanctionsEntryRepository>();
    private readonly ISanctionsMatcher _matcher = Substitute.For<ISanctionsMatcher>();

    public ScreenCustomerCommandHandlerTests()
    {
        // An index in step with the table, offering the whole demo list as candidates: the domain rule decides.
        var inSync = new SanctionsListChecksum(DemoSanctions.Candidates.Count, DemoSanctions.Candidates.Count);
        _entries.GetChecksumAsync(Arg.Any<CancellationToken>()).Returns(inSync);
        _matcher.GetChecksumAsync(Arg.Any<CancellationToken>()).Returns(inSync);
        _matcher.FindCandidatesAsync(Arg.Any<ScreenedName>(), Arg.Any<CancellationToken>()).Returns(DemoSanctions.Candidates);
    }

    private ScreenCustomerCommandHandler Handler() =>
        new(_checks, new SanctionsIndexReadiness(_entries, _matcher), _matcher, _unitOfWork, _clock, _logger);

    private static ScreenCustomerCommand Command(string firstName, string lastName, Guid? customerId = null, Guid? eventId = null) =>
        new(customerId ?? Guid.NewGuid(), firstName, lastName, eventId ?? Guid.NewGuid(), FixedTimeProvider.Default.UtcDateTime.AddSeconds(-5));

    [Fact]
    public async Task A_clean_name_is_cleared_stored_and_committed()
    {
        var command = Command("Rahim", "Uddin");

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.Equal(ScreeningStatus.Cleared, outcome.Status);
        Assert.Null(outcome.ReasonCode);
        Assert.False(outcome.AlreadyScreened);
        _checks.Received(1).Add(Arg.Is<ScreeningCheck>(check =>
            check.Id == outcome.ScreeningId &&
            check.CustomerId == command.CustomerId &&
            check.SourceEventId == command.SourceEventId &&
            check.RequestedOnUtc == command.RequestedOnUtc &&
            check.ScreenedOnUtc == FixedTimeProvider.Default.UtcDateTime &&
            check.DomainEvents.OfType<CustomerScreenedDomainEvent>().Any()));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_name_on_the_sanctions_list_is_flagged()
    {
        var outcome = await Handler().Handle(Command("ivan", "SANCTIONED"), CancellationToken.None);

        Assert.Equal(ScreeningStatus.Flagged, outcome.Status);
        Assert.Equal(ReasonCodes.SanctionsMatch, outcome.ReasonCode);
    }

    [Fact]
    public async Task A_flag_records_the_matched_entry_and_the_score()
    {
        var command = Command("Ivan", "Sanctionned"); // one typo in a long word: still a match, scored below 1

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.Equal(ScreeningStatus.Flagged, outcome.Status);
        _checks.Received(1).Add(Arg.Is<ScreeningCheck>(check =>
            check.MatchedSanctionsEntryId == DemoSanctions.IvanSanctioned && check.MatchScore == 0.95));
    }

    [Fact]
    public async Task Nobody_is_screened_while_the_sanctions_index_is_behind_the_table()
    {
        // Six entries in the table, five indexed: an entry was added and is not searchable yet.
        _entries.GetChecksumAsync(Arg.Any<CancellationToken>()).Returns(new SanctionsListChecksum(6, 6));

        await Assert.ThrowsAsync<SanctionsIndexNotReadyException>(() => Handler().Handle(Command("Rahim", "Uddin"), CancellationToken.None));

        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await _matcher.DidNotReceive().FindCandidatesAsync(Arg.Any<ScreenedName>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_search_that_failed_never_clears_anyone()
    {
        _matcher.FindCandidatesAsync(Arg.Any<ScreenedName>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Domain.Sanctions.SanctionsCandidate>>(_ => throw new SearchUnavailableException("down"));

        await Assert.ThrowsAsync<SearchUnavailableException>(() => Handler().Handle(Command("Rahim", "Uddin"), CancellationToken.None));

        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nobody_is_screened_while_the_sanctions_index_cannot_be_reached()
    {
        _matcher.GetChecksumAsync(Arg.Any<CancellationToken>()).Returns<SanctionsListChecksum>(_ => throw new SearchUnavailableException("down"));

        await Assert.ThrowsAsync<SearchUnavailableException>(() => Handler().Handle(Command("Rahim", "Uddin"), CancellationToken.None));

        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
    }

    [Fact]
    public async Task A_redelivered_request_changes_nothing()
    {
        var command = Command("Ivan", "Sanctioned");
        var first = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), command.CustomerId, ScreenedName.From("Ivan", "Sanctioned"), DemoSanctions.Candidates,
            command.SourceEventId, command.RequestedOnUtc, command.RequestedOnUtc);
        _checks.FindBySourceEventAsync(command.SourceEventId, Arg.Any<CancellationToken>()).Returns(first);

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.True(outcome.AlreadyScreened);
        Assert.Equal(first.Id, outcome.ScreeningId);
        Assert.Equal(ScreeningStatus.Flagged, outcome.Status);
        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private ScreeningCheck ScreenedBefore(Guid customerId, string firstName, string lastName, DateTime requestedOnUtc)
    {
        var check = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), requestedOnUtc, requestedOnUtc.AddSeconds(1));
        _checks.FindLatestForCustomerAsync(customerId, Arg.Any<CancellationToken>()).Returns(check);
        return check;
    }

    [Fact]
    public async Task The_same_details_version_under_a_new_event_id_is_not_screened_or_published_again()
    {
        var command = Command("Ivan", "Sanctioned");
        var first = ScreenedBefore(command.CustomerId, "Ivan", "Sanctioned", command.RequestedOnUtc);

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.True(outcome.AlreadyScreened);
        Assert.Equal(first.Id, outcome.ScreeningId);
        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_older_details_version_arriving_late_does_not_contradict_the_newer_result()
    {
        // KYC created "Ivan Sanctioned", then updated it to "Ivan Rahman"; the update was screened first (cleared).
        var command = Command("Ivan", "Sanctioned");
        var newer = ScreenedBefore(command.CustomerId, "Ivan", "Rahman", command.RequestedOnUtc.AddSeconds(3));

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.True(outcome.AlreadyScreened);
        Assert.Equal(newer.Id, outcome.ScreeningId);
        Assert.Equal(ScreeningStatus.Cleared, outcome.Status);
        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_newer_details_version_is_screened()
    {
        var command = Command("Ivan", "Sanctioned");
        ScreenedBefore(command.CustomerId, "Ivan", "Rahman", command.RequestedOnUtc.AddSeconds(-3));

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.False(outcome.AlreadyScreened);
        Assert.Equal(ScreeningStatus.Flagged, outcome.Status);
        _checks.Received(1).Add(Arg.Any<ScreeningCheck>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_name_never_reaches_the_logs()
    {
        var command = Command("Ivan", "Sanctioned");

        await Handler().Handle(command, CancellationToken.None);

        Assert.NotEmpty(_logger.Messages);
        Assert.All(_logger.Messages, message =>
        {
            Assert.DoesNotContain("ivan", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sanctioned", message, StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain("Ivan", command.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Sanctioned", command.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Rahim", "Uddin", true)]
    [InlineData("", "Uddin", false)]
    [InlineData("Rahim", " ", false)]
    public void The_validator_requires_both_names(string firstName, string lastName, bool valid)
    {
        var result = new ScreenCustomerCommandValidator().Validate(Command(firstName, lastName));

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void Validation_messages_do_not_repeat_the_name()
    {
        var longName = new string('x', 101);

        var result = new ScreenCustomerCommandValidator().Validate(Command(longName, "Uddin"));

        Assert.False(result.IsValid);
        Assert.All(result.Errors, error => Assert.DoesNotContain(longName, error.ErrorMessage, StringComparison.Ordinal));
    }
}
