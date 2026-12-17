using Microsoft.AspNetCore.Mvc.ModelBinding;
using Wallet.Application.Idempotency;

namespace Wallet.API.Http;

/// <summary>The <c>Idempotency-Key</c> request header: required on every POST that moves money.</summary>
internal static class IdempotencyKeyHeader
{
    public const string Name = "Idempotency-Key";

    /// <summary>False, with a model error, when the header is missing, blank or longer than 200 characters.</summary>
    public static bool IsValid(string? value, ModelStateDictionary modelState)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        if (!string.IsNullOrWhiteSpace(value) && value.Length <= IdempotencyKeys.MaxLength)
        {
            return true;
        }

        modelState.AddModelError(Name, $"The {Name} header is required: 1 to {IdempotencyKeys.MaxLength} characters, a new one per request.");
        return false;
    }
}
