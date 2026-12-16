using Mehedi.Core.SharedKernel;

namespace Screening.Domain.ScreeningChecks.Events;

/// <summary>A customer's name was screened. Carries ids and the outcome only, never the name.</summary>
public sealed record CustomerScreenedDomainEvent : BaseDomainEvent
{
    public CustomerScreenedDomainEvent(Guid screeningId, Guid customerId, ScreeningStatus status, string? reasonCode, DateTime occurredOn)
        : base(nameof(CustomerScreenedDomainEvent), screeningId.ToString())
    {
        ScreeningId = screeningId;
        CustomerId = customerId;
        Status = status;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid ScreeningId { get; }

    public Guid CustomerId { get; }

    public ScreeningStatus Status { get; }

    public string? ReasonCode { get; }
}

/// <summary>A transfer was screened.</summary>
public sealed record TransferScreenedDomainEvent : BaseDomainEvent
{
    public TransferScreenedDomainEvent(Guid screeningId, Guid transferId, ScreeningStatus status, string? reasonCode, DateTime occurredOn)
        : base(nameof(TransferScreenedDomainEvent), screeningId.ToString())
    {
        ScreeningId = screeningId;
        TransferId = transferId;
        Status = status;
        ReasonCode = reasonCode;
        OccurredOn = occurredOn;
    }

    public Guid ScreeningId { get; }

    public Guid TransferId { get; }

    public ScreeningStatus Status { get; }

    public string? ReasonCode { get; }
}
