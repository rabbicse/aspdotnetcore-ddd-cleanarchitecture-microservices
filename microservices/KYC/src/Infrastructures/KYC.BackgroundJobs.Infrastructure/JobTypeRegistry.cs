using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using KYC.Application.Abstractions.Jobs;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>
/// The registered job kinds, by stored name and by payload type. A stored kind can only ever resolve to a payload type
/// registered here, which is what keeps job payloads safe to deserialize.
/// </summary>
public sealed class JobTypeRegistry
{
    /// <summary>Payloads and results are plain System.Text.Json (web defaults), without type metadata.</summary>
    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, JobHandlerDescriptor> _byKind = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, JobHandlerDescriptor> _byType = [];

    public JobTypeRegistry(IEnumerable<JobHandlerDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        foreach (var descriptor in descriptors)
        {
            if (_byType.ContainsKey(descriptor.PayloadType))
            {
                continue; // the same handler registered twice
            }

            if (!_byKind.TryAdd(descriptor.Kind, descriptor))
            {
                throw new InvalidOperationException(
                    $"Job kind '{descriptor.Kind}' is declared by both {_byKind[descriptor.Kind].PayloadType.Name} and {descriptor.PayloadType.Name}.");
            }

            _byType.Add(descriptor.PayloadType, descriptor);
        }
    }

    public IReadOnlyCollection<string> Kinds => _byKind.Keys;

    public bool TryGetByKind(string kind, [NotNullWhen(true)] out JobHandlerDescriptor? descriptor) =>
        _byKind.TryGetValue(kind, out descriptor);

    public JobHandlerDescriptor GetByPayloadType(Type payloadType) =>
        _byType.TryGetValue(payloadType, out var descriptor)
            ? descriptor
            : throw new InvalidOperationException(
                $"No job handler is registered for {payloadType.Name}. Call services.AddJobHandler<{payloadType.Name}, THandler>().");
}
