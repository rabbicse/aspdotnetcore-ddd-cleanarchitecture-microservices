using Mehedi.Core.SharedKernel;
using NSubstitute;
using Screening.Application.UseCases.Screenings.Commands;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.ScreeningChecks.Events;

namespace Screening.Application.UnitTests;

public class ScreenTransferCommandHandlerTests
{
    private readonly IScreeningCheckRepository _checks = Substitute.For<IScreeningCheckRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FixedTimeProvider _clock = new();

    private ScreenTransferCommandHandler Handler() => new(_checks, _unitOfWork, _clock, new ListLogger<ScreenTransferCommandHandler>());

    private static ScreenTransferCommand Command(long amount = 10_000, string currency = "BDT", Guid? sender = null, Guid? recipient = null) =>
        new(Guid.NewGuid(), sender ?? Guid.NewGuid(), recipient ?? Guid.NewGuid(), amount, currency, Guid.NewGuid(),
            FixedTimeProvider.Default.UtcDateTime.AddSeconds(-1));

    private void ScreenedAtOnboarding(Guid customerId, string firstName, string lastName)
    {
        var check = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), FixedTimeProvider.Default.UtcDateTime, FixedTimeProvider.Default.UtcDateTime);
        _checks.FindLatestForCustomerAsync(customerId, Arg.Any<CancellationToken>()).Returns(check);
    }

    [Fact]
    public async Task A_transfer_between_customers_Screening_cleared_is_cleared()
    {
        var command = Command();
        ScreenedAtOnboarding(command.SenderCustomerId, "Rahim", "Uddin");
        ScreenedAtOnboarding(command.RecipientCustomerId, "Karim", "Ahmed");

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.Equal(ScreeningStatus.Cleared, outcome.Status);
        Assert.False(outcome.AlreadyScreened);
        _checks.Received(1).Add(Arg.Is<ScreeningCheck>(check =>
            check.TransferId == command.TransferId &&
            check.SenderCustomerId == command.SenderCustomerId &&
            check.RecipientCustomerId == command.RecipientCustomerId &&
            check.Amount == command.Amount &&
            check.SourceEventId == command.SourceEventId));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Customers_Screening_never_saw_count_as_not_flagged()
    {
        var outcome = await Handler().Handle(Command(), CancellationToken.None);

        Assert.Equal(ScreeningStatus.Cleared, outcome.Status);
    }

    [Fact]
    public async Task An_amount_over_50000_BDT_is_flagged()
    {
        var outcome = await Handler().Handle(Command(amount: 5_000_001), CancellationToken.None);

        Assert.Equal(ScreeningStatus.Flagged, outcome.Status);
        Assert.Equal(ReasonCodes.AmountOverLimit, outcome.ReasonCode);
    }

    [Fact]
    public async Task A_recipient_flagged_at_onboarding_flags_the_transfer()
    {
        var command = Command();
        ScreenedAtOnboarding(command.RecipientCustomerId, "Olga", "Embargo");

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.Equal(ReasonCodes.RecipientFlagged, outcome.ReasonCode);
    }

    [Fact]
    public async Task A_sender_flagged_at_onboarding_flags_the_transfer()
    {
        var command = Command();
        ScreenedAtOnboarding(command.SenderCustomerId, "Boris", "Blacklist");

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.Equal(ReasonCodes.SenderFlagged, outcome.ReasonCode);
    }

    [Fact]
    public async Task A_transfer_asked_about_again_is_not_screened_again_but_its_stored_result_is_resent()
    {
        var command = Command(amount: 5_000_001);
        var first = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), command.TransferId, command.SenderCustomerId, command.RecipientCustomerId, command.Amount,
            "BDT", false, false, Guid.NewGuid(), command.RequestedOnUtc, command.RequestedOnUtc);
        first.ClearDomainEvents(); // as loaded from the database
        _checks.FindByTransferAsync(command.TransferId, Arg.Any<CancellationToken>()).Returns(first);
        _clock.Advance(TimeSpan.FromMinutes(5));

        var outcome = await Handler().Handle(command, CancellationToken.None);

        Assert.True(outcome.AlreadyScreened);
        Assert.Equal(first.Id, outcome.ScreeningId);
        Assert.Equal(ReasonCodes.AmountOverLimit, outcome.ReasonCode);
        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
        await _checks.DidNotReceive().FindLatestForCustomerAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());

        // The same result: same screening id (the event id it goes out under), outcome and time; no new decision.
        var resent = Assert.IsType<TransferScreenedDomainEvent>(Assert.Single(first.DomainEvents));
        Assert.Equal(first.Id, resent.ScreeningId);
        Assert.Equal(ScreeningStatus.Flagged, resent.Status);
        Assert.Equal(first.ScreenedOnUtc, resent.OccurredOn);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_second_request_with_a_different_amount_still_gets_the_first_decision()
    {
        var command = Command(amount: 100);
        var first = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), command.TransferId, command.SenderCustomerId, command.RecipientCustomerId, 100,
            "BDT", false, false, Guid.NewGuid(), command.RequestedOnUtc, command.RequestedOnUtc);
        _checks.FindByTransferAsync(command.TransferId, Arg.Any<CancellationToken>()).Returns(first);

        var outcome = await Handler().Handle(command with { Amount = 9_000_000 }, CancellationToken.None);

        Assert.True(outcome.AlreadyScreened);
        Assert.Equal(ScreeningStatus.Cleared, outcome.Status);
        _checks.DidNotReceive().Add(Arg.Any<ScreeningCheck>());
    }

    [Theory]
    [InlineData(100L, "BDT", true)]
    [InlineData(0L, "BDT", false)]
    [InlineData(100L, "USD", false)]
    public void The_validator_checks_amount_and_currency(long amount, string currency, bool valid)
    {
        Assert.Equal(valid, new ScreenTransferCommandValidator().Validate(Command(amount, currency)).IsValid);
    }
}
