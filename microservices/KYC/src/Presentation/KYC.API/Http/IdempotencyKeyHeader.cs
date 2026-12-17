using KYC.Application.Abstractions.Idempotency;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace KYC.API.Http;

/// <summary>The optional <c>Idempotency-Key</c> request header of the <c>POST</c>s that create something (docs/api.md).</summary>
internal static class IdempotencyKeyHeader
{
    public const string Name = "Idempotency-Key";

    /// <summary>Set on a response that repeats the stored answer to an earlier request with the same key.</summary>
    public const string ReplayedHeader = "Idempotency-Replayed";

    /// <summary>True when the header is absent or 1 to 200 characters; otherwise false, with a model error.</summary>
    public static bool IsValid(string? value, ModelStateDictionary modelState)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        if (value is null || IdempotencyKeys.IsValid(value))
        {
            return true;
        }

        modelState.AddModelError(Name, $"The idempotency key must be 1 to {IdempotencyKeys.MaxLength} characters.");
        return false;
    }
}
