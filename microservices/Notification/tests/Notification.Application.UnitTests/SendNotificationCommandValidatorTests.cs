using Notification.Application.UseCases.Notifications.Commands;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UnitTests;

public class SendNotificationCommandValidatorTests
{
    private static readonly SendNotificationCommand Valid = new(
        "wallet-1", Guid.NewGuid(), "wallet.opened.v1", Guid.NewGuid(), NotificationTemplate.Welcome, new TemplateData(Currency: "BDT"));

    private readonly SendNotificationCommandValidator _validator = new();

    [Fact]
    public void A_complete_command_is_valid() => Assert.True(_validator.Validate(Valid).IsValid);

    [Fact]
    public void Key_ids_event_name_and_template_are_required()
    {
        var result = _validator.Validate(Valid with
        {
            Reference = "",
            SourceEventId = Guid.Empty,
            SourceEventName = "",
            CustomerId = Guid.Empty,
            Template = (NotificationTemplate)42,
        });

        Assert.Equal(
            ["CustomerId", "Reference", "SourceEventId", "SourceEventName", "Template"],
            result.Errors.Select(e => e.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reference_longer_than_the_key_allows_is_invalid() =>
        Assert.False(_validator.Validate(Valid with { Reference = new string('r', DeduplicationKey.MaxReferenceLength + 1) }).IsValid);

    [Fact]
    public void A_negative_amount_is_invalid() =>
        Assert.False(_validator.Validate(Valid with { Data = new TemplateData(-1, "BDT") }).IsValid);
}
