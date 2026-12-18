namespace Partners.Application.Randomness;

/// <summary>
/// Random numbers for the fakes' misbehaviour, seeded for a reproducible run (<c>Seed</c>) or not. Tests derive from it
/// and return a fixed sequence.
/// </summary>
public class RandomSource
{
    private readonly Random _random;
    private readonly Lock _lock = new();

    public RandomSource(int? seed = null) => _random = seed is { } value ? new Random(value) : new Random();

    /// <summary>A uniform random number in <c>[0, 1)</c>.</summary>
    public virtual double NextSample()
    {
        lock (_lock)
        {
            return _random.NextDouble();
        }
    }
}

/// <summary>The fake bank's random numbers (<c>Partners:Bank:Seed</c>).</summary>
public class BankRandomSource(int? seed = null) : RandomSource(seed);

/// <summary>The fake card gateway's random numbers (<c>Partners:CardGateway:Seed</c>).</summary>
public class CardRandomSource(int? seed = null) : RandomSource(seed);
