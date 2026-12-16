namespace Screening.Application.UnitTests;

/// <summary>A clock that stands still until told to move.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public static DateTimeOffset Default { get; } = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);

    public FixedTimeProvider() : this(Default) { }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
