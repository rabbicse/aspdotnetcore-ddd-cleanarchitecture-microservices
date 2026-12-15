using FluentValidation;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.Behaviors;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: MediatR handlers, FluentValidation validators and the
    /// logging and validation pipeline behaviors (logging wraps validation), and the background job handlers.
    /// </summary>
    /// <remarks>
    /// Infrastructure projects call <c>AddMediatR</c> themselves to register their own notification
    /// handlers; MediatR merges those registrations, so this method does not need to know about them.
    /// </remarks>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        // Replaced by the observability infrastructure when it is enabled.
        services.TryAddSingleton<IKycMetrics>(NullKycMetrics.Instance);

        // Background jobs this layer knows how to run (queued through IJobScheduler).
        services.AddJobHandler<CreateCustomerJob, CreateCustomerJobHandler>();

        return services
            .AddValidatorsFromAssembly(assembly)
            .AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(assembly);
                cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
                cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            });
    }
}
