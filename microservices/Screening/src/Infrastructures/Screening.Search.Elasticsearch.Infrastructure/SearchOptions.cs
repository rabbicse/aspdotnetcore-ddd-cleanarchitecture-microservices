using System.ComponentModel.DataAnnotations;

namespace Screening.Search.Elasticsearch.Infrastructure;

/// <summary>Settings bound from the <c>Search</c> configuration section.</summary>
public sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>The alias of the sanctions index (every read and write goes through it).</summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9_-]*$")]
    public string SanctionsAlias { get; set; } = "screening-sanctions";

    /// <summary>The alias of the screening checks index.</summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9_-]*$")]
    public string ChecksAlias { get; set; } = "screening-checks";

    /// <summary>Version suffix of the concrete indices (<c>{alias}-v{n}</c>). Bump it when a mapping changes, then re-snapshot.</summary>
    [Range(1, int.MaxValue)]
    public int IndexVersion { get; set; } = 1;

    /// <summary>
    /// Replica shards of both indices: 0 on a single node (a replica is never allocated on the node that holds its
    /// primary, so a 1 there would keep the cluster yellow), 1 on a cluster of three (the ha overlay), so every shard
    /// survives the loss of one node. A dynamic setting: it is applied to existing indices at startup too.
    /// </summary>
    [Range(0, 5)]
    public int NumberOfReplicas { get; set; }

    /// <summary>How long one request to Elasticsearch may take.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How many candidates customer screening asks the index for (the domain decides among them).</summary>
    [Range(1, 500)]
    public int CandidateLimit { get; set; } = 25;

    public string SanctionsIndexName => $"{SanctionsAlias}-v{IndexVersion}";

    public string ChecksIndexName => $"{ChecksAlias}-v{IndexVersion}";
}

/// <summary>The CDC indexer in Screening.Worker (<c>Search:Cdc</c>).</summary>
public sealed class CdcOptions
{
    public const string SectionName = "Search:Cdc";

    /// <summary>Runs the indexer (on in Screening.Worker; off in Testing and in Screening.API).</summary>
    public bool Enabled { get; set; }

    /// <summary>The indexer's consumer group. Its offsets are where indexing resumes after a restart.</summary>
    [Required]
    public string GroupId { get; set; } = "screening-indexer";

    /// <summary>Debezium's topic for <c>sanctions_entries</c> (<c>{topic.prefix}.{table}</c>).</summary>
    [Required]
    public string SanctionsTopic { get; set; } = "screening.cdc.sanctions_entries";

    /// <summary>Debezium's topic for <c>screening_checks</c>.</summary>
    [Required]
    public string ChecksTopic { get; set; } = "screening.cdc.screening_checks";

    /// <summary>The first pause before a failed change is applied again (Elasticsearch down); it doubles up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(30);
}
