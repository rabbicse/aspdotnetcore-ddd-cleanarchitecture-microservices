using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>sanctions_entries</c>: the sanctions list, the source of truth. Debezium replicates it to Kafka
/// (<c>screening.cdc.sanctions_entries</c>) for the search index, so its column names are part of that internal
/// contract (Screening.Search.Elasticsearch.Infrastructure reads them): rename one only together with the indexer.
/// </summary>
internal sealed class SanctionsEntryConfiguration : IEntityTypeConfiguration<SanctionsEntry>
{
    public const string TableName = "sanctions_entries";

    /// <summary>When the demo entries were seeded (a fixed time, so the migration is stable).</summary>
    public static readonly DateTime SeededOnUtc = new(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The seeded demo list: five invented, obviously fake names (docs: the Screening README). Fixed ids, so the seed is
    /// the same in every database.
    /// </summary>
    public static IReadOnlyList<(Guid Id, string FullName, string[] Aliases)> DemoEntries { get; } =
    [
        (new Guid("0193d5a0-0000-7000-8000-000000000001"), "Ivan Sanctioned", []),
        (new Guid("0193d5a0-0000-7000-8000-000000000002"), "Olga Embargo", []),
        (new Guid("0193d5a0-0000-7000-8000-000000000003"), "Boris Blacklist", []),
        (new Guid("0193d5a0-0000-7000-8000-000000000004"), "Mallory Watchlist", []),
        (new Guid("0193d5a0-0000-7000-8000-000000000005"), "Victor Frozen-Assets", ["Viktor Frozenassets"]),
    ];

    public void Configure(EntityTypeBuilder<SanctionsEntry> builder)
    {
        builder.ToTable(TableName);

        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Ignore(entry => entry.DomainEvents);

        builder.Property(entry => entry.FullName).HasColumnName("full_name").HasMaxLength(SanctionsEntry.MaxNameLength).IsRequired();
        builder.Property(entry => entry.NormalisedName).HasColumnName("normalised_name").HasMaxLength(ScreenedName.MaxLength).IsRequired();
        // text[] on PostgreSQL (a JSON array in Debezium's messages).
        builder.PrimitiveCollection(entry => entry.Aliases).HasColumnName("aliases").IsRequired();
        builder.Property(entry => entry.ListSource).HasColumnName("list_source").HasMaxLength(SanctionsEntry.MaxCodeLength).IsRequired();
        builder.Property(entry => entry.Program).HasColumnName("program").HasMaxLength(SanctionsEntry.MaxCodeLength);
        builder.Property(entry => entry.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(entry => entry.AddedOnUtc).HasColumnName("added_on_utc").IsRequired();
        builder.Property(entry => entry.UpdatedOnUtc).HasColumnName("updated_on_utc").IsRequired();
        builder.Property(entry => entry.RemovedOnUtc).HasColumnName("removed_on_utc");
        // +1 on every change: optimistic concurrency, and the (count, sum) fingerprint the worker compares with the index.
        builder.Property(entry => entry.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();

        builder.HasIndex(entry => entry.NormalisedName).HasDatabaseName("ix_sanctions_entries_normalised_name");

        builder.HasData(DemoEntries.Select(entry => new
        {
            entry.Id,
            entry.FullName,
            NormalisedName = ScreenedName.Parse(entry.FullName).Value,
            Aliases = entry.Aliases.ToList(),
            ListSource = "DEMO",
            Program = "DEMO-FICTIONAL",
            IsActive = true,
            AddedOnUtc = SeededOnUtc,
            UpdatedOnUtc = SeededOnUtc,
            RemovedOnUtc = (DateTime?)null,
            Version = 1L,
        }));
    }
}
