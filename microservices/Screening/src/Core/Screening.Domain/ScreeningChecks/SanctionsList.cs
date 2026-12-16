namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// The sanctions list a customer's name is screened against: a tiny rules engine, not a compliance product.
/// </summary>
/// <remarks>
/// <para>
/// Matching: a name matches an entry when every word of the entry appears among the words of the name, in any order,
/// after both were normalised (<see cref="ScreenedName"/>). "Ivan Sanctioned", "SANCTIONED, Ivan" and
/// "Ivan Petrov Sanctioned" all match the entry "Ivan Sanctioned"; "Ivan Sanction" does not.
/// </para>
/// <para>
/// <see cref="Fictional"/> is the seeded list the service runs with. Every entry is invented and obviously fake; it is
/// not, and must never become, a list of real people.
/// </para>
/// </remarks>
public sealed class SanctionsList
{
    private readonly IReadOnlyList<ScreenedName> _entries;

    public SanctionsList(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = [.. entries.Select(ScreenedName.Parse).Distinct()];
    }

    /// <summary>The invented names on <see cref="Fictional"/> (declared first: static initialisers run in order).</summary>
    public static IReadOnlyList<string> FictionalEntries { get; } =
    [
        "Ivan Sanctioned",
        "Olga Embargo",
        "Boris Blacklist",
        "Mallory Watchlist",
        "Victor Frozen-Assets",
    ];

    /// <summary>
    /// The seeded demo list. Register a customer with one of these names (any case, accents or word order) to see the
    /// onboarding flag (case 2): for example first name "Ivan", last name "Sanctioned".
    /// </summary>
    public static SanctionsList Fictional { get; } = new(FictionalEntries);

    /// <summary>How many entries the list has.</summary>
    public int Count => _entries.Count;

    /// <summary>Whether <paramref name="name"/> matches any entry. Says nothing about which one, on purpose.</summary>
    public bool Matches(ScreenedName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var words = name.Tokens.ToHashSet(StringComparer.Ordinal);
        return _entries.Any(entry => entry.Tokens.All(words.Contains));
    }
}
