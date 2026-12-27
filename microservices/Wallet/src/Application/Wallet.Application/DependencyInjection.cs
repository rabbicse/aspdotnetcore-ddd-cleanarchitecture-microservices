using FluentValidation;
using Mehedi.Application.SharedKernel.Behaviors;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.Identity;
using Wallet.Application.Behaviors;
using Wallet.Application.Idempotency;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;

namespace Wallet.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the application layer: Mehedi.Mediator handlers from this assembly, FluentValidation validators and
    /// the pipeline <c>LoggingBehavior → ValidationBehavior → ShardRoutingBehavior → handler</c>, the system clock, and the mapper from domain
    /// events to integration events. LoggingBehavior comes from Mehedi.Application.SharedKernel; ValidationBehavior is
    /// local (the package has none).
    /// </summary>
    public static IServiceCollection AddApplications(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var assembly = typeof(DependencyInjection).Assembly;

        // Code takes TimeProvider; tests swap in a fixed clock.
        services.TryAddSingleton(TimeProvider.System);

        // The caller of a use case: the service itself unless the API replaces it with the token's user (AddAuth).
        services.TryAddSingleton<ICurrentCaller>(SystemCaller.Instance);

        // Which domain events leave the service, and in what shape (the unit of work stages them in the outbox).
        services.TryAddSingleton<IIntegrationEventMapper, WalletIntegrationEventMapper>();

        // One database until the infrastructure registers the shard map (Wallet:Sharding) and the scope's shard session.
        services.TryAddSingleton<IShardScope>(Unsharded.Instance);
        services.TryAddSingleton<IShardTopology>(Unsharded.Instance);
        services.TryAddScoped<IWalletDirectory, LocalWalletDirectory>();
        services.TryAddScoped<IWalletOwnerLookup, ReadStoreWalletOwnerLookup>();

        // Idempotency keys' lifetime and the saga timeouts (defaults; the infrastructure binds "Idempotency" and "Sagas").
        services.AddOptions<IdempotencyOptions>();
        services.AddOptions<SagaOptions>();
        services.AddOptions<ShardingOptions>();

        return services
            .AddValidatorsFromAssembly(assembly)
            .AddMediator(options =>
            {
                options.RegisterServicesFromAssembly(assembly);
                options.AddOpenBehavior(typeof(LoggingBehavior<,>));
                options.AddOpenBehavior(typeof(ValidationBehavior<,>));
                options.AddOpenBehavior(typeof(ShardRoutingBehavior<,>));
            });
    }
}
