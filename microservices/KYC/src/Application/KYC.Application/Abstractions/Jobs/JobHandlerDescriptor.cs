using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KYC.Application.Abstractions.Jobs;

/// <summary>
/// Thrown when a stored payload cannot be turned back into its payload type. Retrying cannot help, so the job fails
/// permanently.
/// </summary>
public sealed class JobPayloadException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// One registered job kind: its stored name, its payload type, and a typed invoker that deserializes the payload
/// (System.Text.Json, declared type only, no polymorphic type names) and calls the handler.
/// </summary>
public sealed class JobHandlerDescriptor
{
    private readonly Func<IServiceProvider, string, JsonSerializerOptions, JobContext, CancellationToken, Task<JobResult>> _invoke;

    private JobHandlerDescriptor(
        string kind,
        Type payloadType,
        int maxAttempts,
        Func<IServiceProvider, string, JsonSerializerOptions, JobContext, CancellationToken, Task<JobResult>> invoke)
    {
        Kind = kind;
        PayloadType = payloadType;
        MaxAttempts = maxAttempts;
        _invoke = invoke;
    }

    public string Kind { get; }

    public Type PayloadType { get; }

    /// <summary>Attempts declared by <see cref="JobKindAttribute.MaxAttempts"/>; 0 means the configured default.</summary>
    public int MaxAttempts { get; }

    /// <summary>Deserializes <paramref name="payloadJson"/> and runs the handler resolved from <paramref name="services"/>.</summary>
    public Task<JobResult> InvokeAsync(
        IServiceProvider services,
        string payloadJson,
        JsonSerializerOptions serializerOptions,
        JobContext context,
        CancellationToken cancellationToken) =>
        _invoke(services, payloadJson, serializerOptions, context, cancellationToken);

    internal static JobHandlerDescriptor Create<TPayload>()
        where TPayload : notnull
    {
        var attribute = typeof(TPayload).GetCustomAttribute<JobKindAttribute>()
            ?? throw new InvalidOperationException(
                $"Job payload {typeof(TPayload).Name} needs a [JobKind(\"area.action.v1\")] attribute.");

        if (string.IsNullOrWhiteSpace(attribute.Kind) || attribute.Kind.Length > JobKindMaxLength)
        {
            throw new InvalidOperationException(
                $"The job kind of {typeof(TPayload).Name} must be 1 to {JobKindMaxLength} characters.");
        }

        return new JobHandlerDescriptor(attribute.Kind, typeof(TPayload), attribute.MaxAttempts, InvokeAsync);

        static async Task<JobResult> InvokeAsync(
            IServiceProvider services,
            string payloadJson,
            JsonSerializerOptions options,
            JobContext context,
            CancellationToken cancellationToken)
        {
            TPayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<TPayload>(payloadJson, options);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                throw new JobPayloadException($"The stored payload is not a valid {typeof(TPayload).Name}.", exception);
            }

            if (payload is null)
            {
                throw new JobPayloadException($"The stored payload of a {typeof(TPayload).Name} job is empty.");
            }

            var handler = services.GetRequiredService<IJobHandler<TPayload>>();
            return await handler.HandleAsync(payload, context, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Longest job kind the store accepts.</summary>
    public const int JobKindMaxLength = 100;
}

public static class JobServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="THandler"/> (scoped) as the handler of <typeparamref name="TPayload"/> jobs.
    /// The payload type must carry a <see cref="JobKindAttribute"/>.
    /// </summary>
    public static IServiceCollection AddJobHandler<TPayload, THandler>(this IServiceCollection services)
        where TPayload : notnull
        where THandler : class, IJobHandler<TPayload>
    {
        services.TryAddScoped<IJobHandler<TPayload>, THandler>();
        services.AddSingleton(JobHandlerDescriptor.Create<TPayload>());
        return services;
    }
}
