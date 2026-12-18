using Mehedi.Core.SharedKernel;
using NSubstitute;
using Screening.Application.UseCases.Screenings.Commands;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UnitTests;

/// <summary>Erasure on <c>kyc.customer-deleted.v1</c>: every stored name of the customer goes at once, idempotently.</summary>
public class ForgetCustomerNameCommandHandlerTests
{
    private readonly IScreeningCheckRepository _checks = Substitute.For<IScreeningCheckRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly FixedTimeProvider _clock = new();
    private readonly ListLogger<ForgetCustomerNameCommandHandler> _logger = new();

    private ForgetCustomerNameCommandHandler Handler() => new(_checks, _unitOfWork, _clock, _logger);

    private static ScreeningCheck Check(Guid customerId, string firstName, string lastName) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), FixedTimeProvider.Default.UtcDateTime.AddDays(-1), FixedTimeProvider.Default.UtcDateTime.AddDays(-1));

    [Fact]
    public async Task Every_stored_name_of_the_deleted_customer_is_erased_and_committed()
    {
        var customerId = Guid.NewGuid();
        var first = Check(customerId, "Ivan", "Sanctioned");
        var second = Check(customerId, "Ivan", "Rahman");
        _checks.ListCustomerChecksHoldingNameAsync(customerId, Arg.Any<CancellationToken>()).Returns([first, second]);

        var erased = await Handler().Handle(new ForgetCustomerNameCommand(customerId, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(2, erased);
        Assert.All([first, second], check =>
        {
            Assert.Null(check.ScreenedName);
            Assert.Equal(FixedTimeProvider.Default.UtcDateTime, check.NameErasedOnUtc);
        });
        // The outcome stays: transfer screening still knows the customer was flagged.
        Assert.Equal(ScreeningStatus.Flagged, first.Status);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        // Ids and counts only in the log.
        Assert.DoesNotContain(_logger.Messages, message => message.Contains("ivan", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_customer_with_nothing_left_to_erase_writes_nothing()
    {
        var customerId = Guid.NewGuid();
        _checks.ListCustomerChecksHoldingNameAsync(customerId, Arg.Any<CancellationToken>()).Returns([]);

        var erased = await Handler().Handle(new ForgetCustomerNameCommand(customerId, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(0, erased);
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void A_command_without_a_customer_is_invalid()
    {
        var result = new ForgetCustomerNameCommandValidator().Validate(new ForgetCustomerNameCommand(Guid.Empty, Guid.NewGuid()));

        Assert.False(result.IsValid);
    }
}
