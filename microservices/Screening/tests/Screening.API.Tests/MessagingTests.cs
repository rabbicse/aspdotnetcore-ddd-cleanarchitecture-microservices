using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Screening.API.Tests;

public class MessagingTests(ScreeningAPIFactory factory) : IClassFixture<ScreeningAPIFactory>
{
    [Fact]
    public void The_unit_of_work_and_the_outbox_are_registered()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetService<IOutbox>());
    }

    [Fact]
    public void Screening_events_are_known_by_name()
    {
        var registry = factory.Services.GetRequiredService<EventTypeRegistry>();

        Assert.Contains("screening.customer-cleared.v1", registry.Names);
        Assert.Contains("screening.customer-flagged.v1", registry.Names);
        Assert.Contains("screening.transfer-cleared.v1", registry.Names);
        Assert.Contains("screening.transfer-flagged.v1", registry.Names);
    }

    [Fact]
    public void The_relay_is_off_in_Testing()
    {
        Assert.False(factory.Services.GetRequiredService<IOptions<OutboxOptions>>().Value.RelayEnabled);
    }
}
