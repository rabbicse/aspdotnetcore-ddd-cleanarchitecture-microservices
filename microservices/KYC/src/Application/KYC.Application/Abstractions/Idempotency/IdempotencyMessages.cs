namespace KYC.Application.Abstractions.Idempotency;

/// <summary>The messages callers see for idempotency-key problems.</summary>
public static class IdempotencyMessages
{
    /// <summary>The 409 when a request with the same key was stored at the same moment.</summary>
    public const string InUse =
        "A request with the same Idempotency-Key is in progress or has just finished. Retry to get its response.";

    /// <summary>The 422 when a key is reused for a different request.</summary>
    public const string KeyReused =
        "This Idempotency-Key was already used for a different request. Use a new key.";
}
