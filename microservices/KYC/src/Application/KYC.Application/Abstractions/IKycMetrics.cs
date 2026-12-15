namespace KYC.Application.Abstractions;

/// <summary>Business metrics of the KYC lifecycle. Recorded after the change has committed.</summary>
public interface IKycMetrics
{
    void CustomerRegistered();

    void CustomerVerified();

    void CustomerRejected();
}

/// <summary>Records nothing. Used when observability is turned off.</summary>
public sealed class NullKycMetrics : IKycMetrics
{
    public static readonly NullKycMetrics Instance = new();

    public void CustomerRegistered()
    {
    }

    public void CustomerVerified()
    {
    }

    public void CustomerRejected()
    {
    }
}
