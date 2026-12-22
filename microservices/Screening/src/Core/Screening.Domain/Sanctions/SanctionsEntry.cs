using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Domain.Sanctions;

/// <summary>
/// One entry of the sanctions list (table <c>sanctions_entries</c>): a listed person's full name and aliases, where the
/// listing comes from (<see cref="ListSource"/>, <see cref="Program"/>) and whether it is still in force. The list is
/// data, kept by operators through the admin API; the seeded demo entries are invented and obviously fake.
/// </summary>
/// <remarks>
/// <para>
/// PostgreSQL is the source of truth. Debezium replicates every change of this table to Kafka
/// (<c>screening.cdc.sanctions_entries</c>), and Screening.Worker indexes it into Elasticsearch, where customer names are
/// matched. <see cref="Version"/> goes up by one on every change: the worker compares the table's (count, sum of
/// versions) with the index's to know the index has caught up before it screens anyone.
/// </para>
/// <para>
/// An entry is never deleted, only removed (<see cref="Remove"/>, a soft delete): the index keeps it as inactive, so a
/// past flag can still be traced to the entry that caused it. Removing or updating twice is a no-op, so <c>PUT</c> and
/// <c>DELETE</c> are safe to repeat.
/// </para>
/// </remarks>
public sealed class SanctionsEntry : AggregateRoot<Guid>
{
    /// <summary>The longest full name or alias accepted.</summary>
    public const int MaxNameLength = 200;

    /// <summary>How many aliases an entry may have.</summary>
    public const int MaxAliases = 20;

    /// <summary>The longest list source or program code.</summary>
    public const int MaxCodeLength = 64;

    /// <summary>Required by EF Core.</summary>
    private SanctionsEntry() { }

    private SanctionsEntry(Guid id) : base(id)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("A sanctions entry needs an id.");
        }
    }

    /// <summary>The listed name as published, e.g. "Victor Frozen-Assets".</summary>
    public string FullName { get; private set; } = string.Empty;

    /// <summary><see cref="FullName"/> normalised (<see cref="ScreenedName"/>): "victor frozen assets".</summary>
    public string NormalisedName { get; private set; } = string.Empty;

    /// <summary>Other names the person is listed under; each is matched like the full name.</summary>
    public IReadOnlyList<string> Aliases { get; private set; } = [];

    /// <summary>The list the entry comes from, e.g. "DEMO".</summary>
    public string ListSource { get; private set; } = string.Empty;

    /// <summary>The sanctions programme, e.g. "DEMO-FICTIONAL"; optional.</summary>
    public string? Program { get; private set; }

    /// <summary>False once removed: an inactive entry never matches.</summary>
    public bool IsActive { get; private set; }

    public DateTime AddedOnUtc { get; private set; }

    /// <summary>When the entry last changed (added, updated or removed).</summary>
    public DateTime UpdatedOnUtc { get; private set; }

    public DateTime? RemovedOnUtc { get; private set; }

    /// <summary>1 when added, +1 on every change. Also the optimistic-concurrency token.</summary>
    public long Version { get; private set; }

    /// <summary>Adds an entry to the list.</summary>
    /// <exception cref="DomainException">A name has fewer than two words, is too long, or the codes are invalid.</exception>
    public static SanctionsEntry Create(
        Guid id, string fullName, IEnumerable<string>? aliases, string listSource, string? program, DateTime now)
    {
        var entry = new SanctionsEntry(id) { IsActive = true, AddedOnUtc = now, UpdatedOnUtc = now, Version = 1 };
        entry.Apply(Normalise(fullName, aliases, listSource, program));
        return entry;
    }

    /// <summary>
    /// Replaces the entry's names and codes. Returns false, and changes nothing, when they are already the same (a
    /// repeated <c>PUT</c>).
    /// </summary>
    /// <exception cref="DomainException">The entry was removed, or the new values are invalid.</exception>
    public bool Update(string fullName, IEnumerable<string>? aliases, string listSource, string? program, DateTime now)
    {
        if (!IsActive)
        {
            throw new DomainException("A removed sanctions entry cannot be changed.");
        }

        var values = Normalise(fullName, aliases, listSource, program);
        if (values.FullName == FullName
            && values.Aliases.SequenceEqual(Aliases, StringComparer.Ordinal)
            && values.ListSource == ListSource
            && values.Program == Program)
        {
            return false;
        }

        Apply(values);
        Touch(now);
        return true;
    }

    /// <summary>Takes the entry off the list (soft delete). Returns false when it was removed already.</summary>
    public bool Remove(DateTime now)
    {
        if (!IsActive)
        {
            return false;
        }

        IsActive = false;
        RemovedOnUtc = now;
        Touch(now);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="name"/> can be an entry's full name or alias: at most <see cref="MaxNameLength"/>
    /// characters once trimmed and at least two words (letters or digits) once normalised (<see cref="ScreenedName"/>).
    /// The single rule: <see cref="Create"/> and <see cref="Update"/> enforce it, and the API's validator asks it.
    /// </summary>
    public static bool IsListedName(string? name) => CheckListedName(name, "name").Problem is null;

    /// <summary>The entry as the matcher sees it.</summary>
    public SanctionsCandidate ToCandidate() => new(Id, FullName, Aliases);

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    private void Touch(DateTime now)
    {
        UpdatedOnUtc = now;
        Version++;
    }

    private void Apply(Values values)
    {
        FullName = values.FullName;
        NormalisedName = values.NormalisedName;
        Aliases = values.Aliases;
        ListSource = values.ListSource;
        Program = values.Program;
    }

    private static Values Normalise(string fullName, IEnumerable<string>? aliases, string listSource, string? program)
    {
        var name = ListedName(fullName, "full name");

        // Aliases: trimmed, each a valid name, without repeats of the full name or of each other (after normalising).
        var seen = new HashSet<string>(StringComparer.Ordinal) { name.Normalised.Value };
        var cleanAliases = new List<string>();
        foreach (var alias in aliases ?? [])
        {
            var listed = ListedName(alias, "alias");
            if (seen.Add(listed.Normalised.Value))
            {
                cleanAliases.Add(listed.Text);
            }
        }

        if (cleanAliases.Count > MaxAliases)
        {
            throw new DomainException($"A sanctions entry may have at most {MaxAliases} aliases.");
        }

        return new Values(name.Text, name.Normalised.Value, cleanAliases, Code(listSource, "list source")!, Code(program, "program", optional: true));
    }

    private static (string Text, ScreenedName Normalised) ListedName(string? text, string what)
    {
        var (trimmed, normalised, problem) = CheckListedName(text, what);
        if (problem is not null || normalised is null)
        {
            throw new DomainException(problem ?? $"A sanctions entry's {what} is not a valid name.");
        }

        return (trimmed, normalised);
    }

    // The one rule for a full name or an alias (IsListedName, Create, Update): trimmed, at most MaxNameLength
    // characters, and at least two words once normalised. Returns the problem instead of throwing, so a validator can ask.
    private static (string Text, ScreenedName? Normalised, string? Problem) CheckListedName(string? text, string what)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length > MaxNameLength)
        {
            return (trimmed, null, $"A sanctions entry's {what} may have at most {MaxNameLength} characters.");
        }

        // One word would flag everyone who shares it: an entry names a person by at least two words.
        var normalised = ScreenedName.Normalise(trimmed);
        if (normalised.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2)
        {
            return (trimmed, null, $"A sanctions entry's {what} needs at least two words.");
        }

        if (normalised.Length > ScreenedName.MaxLength)
        {
            return (trimmed, null, $"A sanctions entry's {what} may have at most {ScreenedName.MaxLength} characters once normalised.");
        }

        return (trimmed, ScreenedName.Parse(trimmed), null);
    }

    private static string? Code(string? value, string what, bool optional = false)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return optional ? null : throw new DomainException($"A sanctions entry needs a {what}.");
        }

        if (trimmed.Length > MaxCodeLength)
        {
            throw new DomainException($"A sanctions entry's {what} may have at most {MaxCodeLength} characters.");
        }

        return trimmed;
    }

    private sealed record Values(string FullName, string NormalisedName, IReadOnlyList<string> Aliases, string ListSource, string? Program);
}
