using System.Diagnostics.Metrics;
using KYC.Application.Abstractions;

namespace KYC.Observability.Infrastructure;

/// <summary>The KYC lifecycle counters on the <see cref="KycDiagnostics.MeterName"/> meter.</summary>
public sealed class KycMetrics : IKycMetrics
{
    private readonly Counter<long> _registered;
    private readonly Counter<long> _verified;
    private readonly Counter<long> _rejected;

    public KycMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        var meter = meterFactory.Create(KycDiagnostics.MeterName);
        _registered = meter.CreateCounter<long>(
            "kyc.customers.registered", unit: "{customer}", description: "Customers registered (KYC pending).");
        _verified = meter.CreateCounter<long>(
            "kyc.customers.verified", unit: "{customer}", description: "Customers that passed KYC verification.");
        _rejected = meter.CreateCounter<long>(
            "kyc.customers.rejected", unit: "{customer}", description: "Customers that failed KYC verification.");
    }

    public void CustomerRegistered() => _registered.Add(1);

    public void CustomerVerified() => _verified.Add(1);

    public void CustomerRejected() => _rejected.Add(1);
}
