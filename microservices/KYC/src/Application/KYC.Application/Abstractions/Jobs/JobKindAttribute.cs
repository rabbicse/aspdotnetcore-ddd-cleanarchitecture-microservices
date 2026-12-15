namespace KYC.Application.Abstractions.Jobs;

/// <summary>
/// Gives a job payload type its stable stored name, <c>{area}.{action}.v{version}</c>, for example
/// <c>customers.create.v1</c>. The name, not the .NET type name, is what the job table stores, so renaming or moving
/// the class does not break queued jobs. Change the version when the payload shape changes incompatibly.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class JobKindAttribute(string kind) : Attribute
{
    public string Kind { get; } = kind;

    /// <summary>Attempts before the job fails for good. 0 uses the configured default (<c>BackgroundJobs:MaxAttempts</c>).</summary>
    public int MaxAttempts { get; init; }
}
