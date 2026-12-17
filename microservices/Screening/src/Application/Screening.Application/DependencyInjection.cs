using FluentValidation;
using Screening.Application.Abstractions;
using Screening.Application.Behaviors;
using Screening.Application.IntegrationEvents;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.Queries;
using Mehedi.Application.SharedKernel.Behaviors;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Screening.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: Mehedi.Mediator handlers from this assembly, FluentValidation validators and
    /// the pipeline <c>LoggingBehavior → ValidationBehavior → handler</c>, the system clock, and the mapper from domain
    /// events to integration events. LoggingBehavior comes from Mehedi.Application.SharedKernel; ValidationBehavior is
    /// local (the package has none).
    /// </summary>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var assembly = typeof(DependencyInjection).Assembly;

        // Code takes TimeProvider; tests swap in a fixed clock.
        services.TryAddSingleton(TimeProvider.System);

        // Which domain events leave the service, and in what shape (the unit of work stages them in the outbox).
        services.TryAddSingleton<IIntegrationEventMapper, ScreeningIntegrationEventMapper>();

        // Customer screening waits until the sanctions index has caught up with the table.
        services.TryAddScoped<SanctionsIndexReadiness>();

        // Idempotency-Key lifetime and cleanup (docs/idempotency.md).
        services.AddOptions<IdempotencyOptions>().BindConfiguration(IdempotencyOptions.SectionName);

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
