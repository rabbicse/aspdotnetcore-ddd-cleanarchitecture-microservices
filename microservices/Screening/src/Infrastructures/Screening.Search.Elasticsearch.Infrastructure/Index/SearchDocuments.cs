using System.Text.Json.Serialization;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// A sanctions entry in the index: a copy of its <c>sanctions_entries</c> row (document id = entry id), written by the
/// CDC indexer only. Removed entries stay, with <see cref="IsActive"/> false.
/// </summary>
public sealed record SanctionsDocument
{
    [JsonPropertyName("id")] public required string Id { get; init; }

    [JsonPropertyName("fullName")] public required string FullName { get; init; }

    [JsonPropertyName("aliases")] public IReadOnlyList<string> Aliases { get; init; } = [];

    [JsonPropertyName("normalisedName")] public string? NormalisedName { get; init; }

    [JsonPropertyName("listSource")] public string? ListSource { get; init; }

    [JsonPropertyName("program")] public string? Program { get; init; }

    [JsonPropertyName("isActive")] public bool IsActive { get; init; }

    [JsonPropertyName("addedOnUtc")] public DateTime? AddedOnUtc { get; init; }

    [JsonPropertyName("updatedOnUtc")] public DateTime? UpdatedOnUtc { get; init; }

    [JsonPropertyName("removedOnUtc")] public DateTime? RemovedOnUtc { get; init; }

    [JsonPropertyName("version")] public long Version { get; init; }
}

/// <summary>A screening check in the index: a copy of its <c>screening_checks</c> row (document id = check id).</summary>
public sealed record ScreeningCheckDocument
{
    [JsonPropertyName("id")] public required string Id { get; init; }

    [JsonPropertyName("kind")] public string? Kind { get; init; }

    [JsonPropertyName("status")] public string? Status { get; init; }

    [JsonPropertyName("reasonCode")] public string? ReasonCode { get; init; }

    [JsonPropertyName("customerId")] public string? CustomerId { get; init; }

    /// <summary>Indexed for search, never returned (excluded from <c>_source</c>); erased when the row's name is.</summary>
    [JsonPropertyName("screenedName")] public string? ScreenedName { get; init; }

    [JsonPropertyName("nameErasedOnUtc")] public DateTime? NameErasedOnUtc { get; init; }

    [JsonPropertyName("transferId")] public string? TransferId { get; init; }

    [JsonPropertyName("senderCustomerId")] public string? SenderCustomerId { get; init; }

    [JsonPropertyName("recipientCustomerId")] public string? RecipientCustomerId { get; init; }

    [JsonPropertyName("amount")] public long? Amount { get; init; }

    [JsonPropertyName("currency")] public string? Currency { get; init; }

    [JsonPropertyName("requestedOnUtc")] public DateTime? RequestedOnUtc { get; init; }

    [JsonPropertyName("screenedOnUtc")] public DateTime? ScreenedOnUtc { get; init; }

    [JsonPropertyName("matchedSanctionsEntryId")] public string? MatchedSanctionsEntryId { get; init; }

    [JsonPropertyName("matchScore")] public double? MatchScore { get; init; }

    /// <summary>Never the name, even if a caller forgets it is personal data.</summary>
    public override string ToString() => $"ScreeningCheckDocument {{ Id = {Id} }}";
}
