using System.ComponentModel.DataAnnotations;

namespace KYC.Search.Elasticsearch.Infrastructure;

/// <summary>Settings bound from the <c>Search</c> configuration section.</summary>
public sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>
    /// The alias every read and write goes through. It points at a versioned index (<see cref="IndexName"/>),
    /// so a mapping change can be rolled out by building <c>-v2</c> and swapping the alias.
    /// </summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9_-]*$", ErrorMessage = "Search:IndexAlias must be a lowercase Elasticsearch index name.")]
    public string IndexAlias { get; set; } = "kyc-customers";

    /// <summary>Version suffix of the concrete index the alias points at. Bump it when the mapping changes.</summary>
    [Range(1, int.MaxValue)]
    public int IndexVersion { get; set; } = 1;

    /// <summary>How long a single request to Elasticsearch may take.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The concrete, versioned index, e.g. <c>kyc-customers-v1</c>.</summary>
    public string IndexName => $"{IndexAlias}-v{IndexVersion}";
}
