using Microsoft.EntityFrameworkCore;
using Screening.Domain.Sanctions;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>What Debezium relies on in PostgreSQL: the publication over exactly the two replicated tables, and the seed.</summary>
[Trait("Category", "Integration")]
public sealed class PublicationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_migration_publishes_sanctions_entries_and_screening_checks_only()
    {
        await using var context = postgres.CreateContext();

        var tables = await context.Database
            .SqlQuery<string>($"SELECT tablename AS \"Value\" FROM pg_publication_tables WHERE pubname = 'screening_cdc' ORDER BY tablename")
            .ToListAsync();

        Assert.Equal(["sanctions_entries", "screening_checks"], tables);
    }

    [Fact]
    public async Task The_demo_list_is_seeded_with_its_aliases()
    {
        await using var context = postgres.CreateContext();

        var entries = await context.Set<SanctionsEntry>().AsNoTracking().OrderBy(entry => entry.Id).ToListAsync();

        Assert.Equal(DemoSanctions.Candidates.Select(candidate => candidate.EntryId), entries.Select(entry => entry.Id));
        Assert.All(entries, entry => Assert.Equal(1, entry.Version));
        Assert.Equal(["Viktor Frozenassets"], entries.Single(entry => entry.Id == DemoSanctions.VictorFrozenAssets).Aliases);
    }
}
