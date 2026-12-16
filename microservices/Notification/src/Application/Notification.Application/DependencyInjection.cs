using FluentValidation;
using Notification.Application.Behaviors;
using Mehedi.Application.SharedKernel.Behaviors;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Notification.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: Mehedi.Mediator handlers from this assembly, FluentValidation validators and
    /// the pipeline <c>LoggingBehavior → ValidationBehavior → handler</c>, and the system clock. LoggingBehavior comes from
    /// Mehedi.Application.SharedKernel; ValidationBehavior is local (the package has none).
    /// </summary>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var assembly = typeof(DependencyInjection).Assembly;

        // Code takes TimeProvider; tests swap in a fixed clock.
        services.TryAddSingleton(TimeProvider.System);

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
