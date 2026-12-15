namespace KYC.Application.Abstractions;

/// <summary>
/// Gives an integration event its stable wire name: <c>{service}.{event-in-kebab-case}.v{version}</c>,
/// for example <c>kyc.customer-verified.v1</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class IntegrationEventNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
