using FluentValidation;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.Behaviors;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Jobs;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Application.UseCases.Screening;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: mediator handlers (Mehedi.Mediator), FluentValidation validators and the
    /// logging and validation pipeline behaviors (logging wraps validation), and the background job handlers.
    /// </summary>
    /// <remarks>
    /// Infrastructure projects call <c>AddMediator</c> themselves to register their own notification
    /// handlers; AddMediator is safe to call more than once and merges them, so this method does not need to know about them.
    /// </remarks>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        // Replaced by the observability infrastructure when it is enabled.
        services.TryAddSingleton<IKycMetrics>(NullKycMetrics.Instance);
        // The service itself (worker, jobs); the API replaces it with the caller of the request.
        services.TryAddSingleton<ICurrentCaller>(SystemCaller.Instance);

        // Background jobs this layer knows how to run (queued through IJobScheduler).
        services.AddJobHandler<CreateCustomerJob, CreateCustomerJobHandler>();

        return services
            .AddValidatorsFromAssembly(assembly)
            .AddMediator(cfg =>
            {
                cfg.RegisterServicesFromAssembly(assembly);
                cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
                cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            });
    }

    /// <summary>
    /// Subscribes <see cref="CustomerProjectionHandler"/> to every customer event, so the read side (the registered
    /// <see cref="ICustomerProjection"/>s and the cache) follows the write model. Used by KYC.Worker.
    /// </summary>
    public static EventBusBuilder AddCustomerProjections(this EventBusBuilder bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        return bus
            .AddEventsFromAssembly(typeof(DependencyInjection).Assembly)
            .AddHandler<CustomerCreatedIntegrationEvent, CustomerProjectionHandler>()
            .AddHandler<CustomerUpdatedIntegrationEvent, CustomerProjectionHandler>()
            .AddHandler<CustomerVerifiedIntegrationEvent, CustomerProjectionHandler>()
            .AddHandler<CustomerRejectedIntegrationEvent, CustomerProjectionHandler>()
            .AddHandler<CustomerDocumentUploadedIntegrationEvent, CustomerProjectionHandler>()
            .AddHandler<CustomerDeletedIntegrationEvent, CustomerProjectionHandler>();
    }

    /// <summary>
    /// Subscribes <see cref="ScreeningResultHandler"/> to Screening's customer results
    /// (<c>screening.customer-cleared.v1</c>, <c>screening.customer-flagged.v1</c> on <see cref="ScreeningTopics.Results"/>),
    /// so they verify or reject the customer. Used by KYC.Worker.
    /// </summary>
    public static EventBusBuilder AddScreeningResults(this EventBusBuilder bus)
    {
        ArgumentNullException.ThrowIfNull(bus);

        return bus
            .AddHandler<CustomerClearedIntegrationEvent, ScreeningResultHandler>()
            .AddHandler<CustomerFlaggedIntegrationEvent, ScreeningResultHandler>();
    }
}
