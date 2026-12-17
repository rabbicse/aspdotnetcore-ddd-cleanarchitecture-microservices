using Screening.Domain.ScreeningChecks;

namespace Screening.Domain.Sanctions;

/// <summary>
/// A sanctions entry offered for a decision: its id, its full name and its aliases, as listed. The search index finds
/// candidates (recall); <see cref="SanctionsMatchRule"/> decides (precision).
/// </summary>
public sealed record SanctionsCandidate(Guid EntryId, string FullName, IReadOnlyList<string> Aliases)
{
    /// <summary>Never the names: a candidate must not put a listed name in a log line by accident.</summary>
    public override string ToString() => $"SanctionsCandidate {{ EntryId = {EntryId} }}";
}

/// <summary>A decided match: the entry and how close the customer's name came to it (0..1, 1 = every word exact).</summary>
public sealed record SanctionsMatch(Guid EntryId, double Score);

/// <summary>
/// Decides whether a customer's name matches a sanctions entry. Explicit and deterministic: the same name and entries
/// always give the same answer, whatever the search engine scored. The search index only narrows the list down.
/// </summary>
/// <remarks>
/// <para>Both names are normalised first (<see cref="ScreenedName"/>: case, accents and punctuation ignored). Then:</para>
/// <list type="number">
/// <item><b>Every word of the listed name must be found</b> among the customer's words, each customer word used once,
/// in any order. Extra customer words (a middle name) don't matter: "Ivan Petrov Sanctioned" matches "Ivan
/// Sanctioned"; "Ivan" alone does not.</item>
/// <item><b>A listed word of <see cref="FuzzyMinLength"/> (6) letters or more may be found with one typo</b> (one
/// insertion, deletion, substitution or swap of neighbouring letters: optimal string alignment distance 1). Shorter
/// words must be exact, so "Ivana" is not "Ivan" and "Doris" is not "Boris". "Sanctionned" and "Sanctoined" are
/// "Sanctioned"; "Sanction" (two letters short) is not.</item>
/// <item><b>The score must reach <see cref="MinimumScore"/> (0.9).</b> The score is the mean over the listed words of
/// <c>1 - distance / length</c>. In practice: one typo in a name of two or more words, never two typos in a short
/// name ("Malory Watchlst" scores 0.87 and is not a match).</item>
/// </list>
/// <para>Aliases are matched exactly like the full name; the best score over the entry's names counts. Among several
/// matching entries the highest score wins, then the lowest id (so the answer never depends on the search order).</para>
/// </remarks>
public static class SanctionsMatchRule
{
    /// <summary>Listed words at least this long may match with one typo; shorter ones must be exact.</summary>
    public const int FuzzyMinLength = 6;

    /// <summary>The typos allowed in one listed word of <see cref="FuzzyMinLength"/> letters or more.</summary>
    public const int MaxEditsPerWord = 1;

    /// <summary>The lowest score that is a match.</summary>
    public const double MinimumScore = 0.9;

    /// <summary>The best match among <paramref name="candidates"/>, or <see langword="null"/> when none matches.</summary>
    public static SanctionsMatch? BestMatch(ScreenedName name, IEnumerable<SanctionsCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(candidates);

        SanctionsMatch? best = null;
        foreach (var candidate in candidates)
        {
            var score = Score(name, candidate);
            if (score is null)
            {
                continue;
            }

            if (best is null || score > best.Score || (score == best.Score && candidate.EntryId.CompareTo(best.EntryId) < 0))
            {
                best = new SanctionsMatch(candidate.EntryId, score.Value);
            }
        }

        return best;
    }

    /// <summary>The candidate's best score over its full name and aliases, if one of them matches; otherwise null.</summary>
    public static double? Score(ScreenedName name, SanctionsCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(candidate);

        double? best = null;
        foreach (var listed in candidate.Aliases.Prepend(candidate.FullName))
        {
            var tokens = ScreenedName.Normalise(listed ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var score = Score(name.Tokens, tokens);
            if (score >= MinimumScore && (best is null || score > best))
            {
                best = score;
            }
        }

        return best;
    }

    /// <summary>
    /// The score of the customer's words against one listed name (0 when a listed word is not found). Exact words are
    /// paired first, then the rest by the smallest distance, each customer word used once.
    /// </summary>
    internal static double Score(IReadOnlyList<string> nameTokens, IReadOnlyList<string> listedTokens)
    {
        if (listedTokens.Count == 0)
        {
            return 0;
        }

        var unused = nameTokens.ToList();
        var total = 0.0;
        var fuzzy = new List<string>();

        foreach (var listed in listedTokens)
        {
            var exact = unused.IndexOf(listed);
            if (exact >= 0)
            {
                unused.RemoveAt(exact);
                total += 1;
            }
            else
            {
                fuzzy.Add(listed);
            }
        }

        foreach (var listed in fuzzy)
        {
            if (listed.Length < FuzzyMinLength)
            {
                return 0;
            }

            var bestIndex = -1;
            var bestDistance = int.MaxValue;
            for (var i = 0; i < unused.Count; i++)
            {
                var distance = Distance(listed, unused[i], MaxEditsPerWord);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0 || bestDistance > MaxEditsPerWord)
            {
                return 0;
            }

            unused.RemoveAt(bestIndex);
            total += 1 - ((double)bestDistance / listed.Length);
        }

        return total / listedTokens.Count;
    }

    /// <summary>
    /// Optimal string alignment distance (Levenshtein plus swaps of neighbouring letters, as Elasticsearch's fuzzy
    /// queries count them), or <c>max + 1</c> once it is certainly above <paramref name="max"/>.
    /// </summary>
    public static int Distance(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max)
        {
            return max + 1;
        }

        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return Math.Min(d[a.Length, b.Length], max + 1);
    }
}
