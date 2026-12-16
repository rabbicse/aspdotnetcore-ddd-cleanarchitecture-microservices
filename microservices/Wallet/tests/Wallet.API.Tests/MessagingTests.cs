using Mehedi.Core.SharedKernel;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Wallet.API.Tests;

public class MessagingTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    [Fact]
    public void The_unit_of_work_and_the_outbox_are_registered()
    {
        using var scope = factory.Services.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetService<IOutbox>());
    }

    [Fact]
    public void Wallet_events_are_known_by_name()
    {
        var registry = factory.Services.GetRequiredService<EventTypeRegistry>();

        Assert.Contains("wallet.opened.v1", registry.Names);
        Assert.Contains("wallet.transfer-screening-requested.v1", registry.Names);
        Assert.Contains("wallet.payout-requested.v1", registry.Names);
    }

    [Fact]
    public void The_relay_is_off_in_Testing()
    {
        Assert.False(factory.Services.GetRequiredService<IOptions<OutboxOptions>>().Value.RelayEnabled);
    }
}
