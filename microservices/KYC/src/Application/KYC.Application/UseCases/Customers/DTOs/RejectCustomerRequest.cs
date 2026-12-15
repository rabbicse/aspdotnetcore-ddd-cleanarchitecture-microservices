using System.ComponentModel.DataAnnotations;

namespace KYC.Application.UseCases.Customers.DTOs;

/// <summary>Body of <c>POST /api/customers/{id}/reject</c>.</summary>
public sealed record RejectCustomerRequest
{
    /// <summary>Why the customer failed verification. Required, at most 500 characters.</summary>
    [Required]
    [MaxLength(500)]
    public string Reason { get; init; } = string.Empty;
}
