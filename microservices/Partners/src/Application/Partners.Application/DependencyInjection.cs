using FluentValidation;
using Mehedi.Application.SharedKernel.Behaviors;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Partners.Application.Abstractions;
using Partners.Application.Behaviors;
using Partners.Application.IntegrationEvents;
using Partners.Application.Randomness;
using Partners.Application.UseCases.BankPayments;
using Partners.Application.UseCases.CardCharges;

namespace Partners.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: Mehedi.Mediator handlers from this assembly, FluentValidation validators and
    /// the pipeline <c>LoggingBehavior → ValidationBehavior → handler</c>, the system clock, the mapper from domain
    /// events to integration events, and the fakes' random sources (seeded from <c>Partners:Bank:Seed</c> and
    /// <c>Partners:CardGateway:Seed</c>). The options are bound by the infrastructure.
    /// </summary>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var assembly = typeof(DependencyInjection).Assembly;

        // Code takes TimeProvider; tests swap in a fixed clock.
        services.TryAddSingleton(TimeProvider.System);

        // Which domain events leave the service, and in what shape (the unit of work stages them in the outbox).
        services.TryAddSingleton<IIntegrationEventMapper, PartnersIntegrationEventMapper>();

        services.AddOptions<FakeBankOptions>();
        services.AddOptions<CardGatewayOptions>();
        services.TryAddSingleton(provider => new BankRandomSource(provider.GetRequiredService<IOptions<FakeBankOptions>>().Value.Seed));
        services.TryAddSingleton(provider => new CardRandomSource(provider.GetRequiredService<IOptions<CardGatewayOptions>>().Value.Seed));

        return services
            .AddValidatorsFromAssembly(assembly)
            .AddMediator(options =>
            {
                options.RegisterServicesFromAssembly(assembly);
                options.AddOpenBehavior(typeof(LoggingBehavior<,>));
                options.AddOpenBehavior(typeof(ValidationBehavior<,>));
            });
    }
}
