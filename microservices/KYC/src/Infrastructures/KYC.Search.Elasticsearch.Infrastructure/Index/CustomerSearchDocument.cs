using System.Text.Json.Serialization;

namespace KYC.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// What the search index stores for one customer. The Elasticsearch document id is the customer id, so indexing the
/// same customer again replaces the document (idempotent).
/// </summary>
/// <remarks>
/// Data minimisation: only what search needs is indexed. Date of birth, street, state and zip code are personal data
/// that nobody searches by, so they never leave the system of record. The mapping is <c>dynamic: strict</c>, so a
/// field added here without a mapping change is rejected instead of silently indexed.
/// </remarks>
public sealed record CustomerSearchDocument
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("firstName")]
    public required string FirstName { get; init; }

    [JsonPropertyName("lastName")]
    public required string LastName { get; init; }

    [JsonPropertyName("fullName")]
    public required string FullName { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("city")]
    public string? City { get; init; }

    [JsonPropertyName("country")]
    public string? Country { get; init; }

    /// <summary>When the event that produced this version of the document happened (UTC).</summary>
    [JsonPropertyName("updatedOn")]
    public DateTime UpdatedOn { get; init; }
}
