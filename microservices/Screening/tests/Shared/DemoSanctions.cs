using Screening.Domain.Sanctions;

namespace Screening.Tests.Shared;

/// <summary>
/// The seeded demo list (the migration's five invented names, same ids) as matcher candidates, for tests that need a
/// sanctions list without Elasticsearch. Linked into every test project (tests/Directory.Build.props).
/// </summary>
public static class DemoSanctions
{
    public static readonly Guid IvanSanctioned = new("0193d5a0-0000-7000-8000-000000000001");
    public static readonly Guid OlgaEmbargo = new("0193d5a0-0000-7000-8000-000000000002");
    public static readonly Guid BorisBlacklist = new("0193d5a0-0000-7000-8000-000000000003");
    public static readonly Guid MalloryWatchlist = new("0193d5a0-0000-7000-8000-000000000004");
    public static readonly Guid VictorFrozenAssets = new("0193d5a0-0000-7000-8000-000000000005");

    public static IReadOnlyList<SanctionsCandidate> Candidates { get; } =
    [
        new(IvanSanctioned, "Ivan Sanctioned", []),
        new(OlgaEmbargo, "Olga Embargo", []),
        new(BorisBlacklist, "Boris Blacklist", []),
        new(MalloryWatchlist, "Mallory Watchlist", []),
        new(VictorFrozenAssets, "Victor Frozen-Assets", ["Viktor Frozenassets"]),
    ];
}
