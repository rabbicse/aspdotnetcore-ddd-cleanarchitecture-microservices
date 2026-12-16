using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Payout.API.Tests;

public class MessagingTests(PayoutAPIFactory factory) : IClassFixture<PayoutAPIFactory>
{
    [Fact]
    public void The_unit_of_work_and_the_outbox_are_registered()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetService<IOutbox>());
    }

    [Fact]
    public void Payout_events_are_known_by_name()
    {
        var registry = factory.Services.GetRequiredService<EventTypeRegistry>();

        Assert.Contains("payout.succeeded.v1", registry.Names);
        Assert.Contains("payout.failed.v1", registry.Names);
    }

    [Fact]
    public void The_relay_is_off_in_Testing()
    {
        Assert.False(factory.Services.GetRequiredService<IOptions<OutboxOptions>>().Value.RelayEnabled);
    }
}
