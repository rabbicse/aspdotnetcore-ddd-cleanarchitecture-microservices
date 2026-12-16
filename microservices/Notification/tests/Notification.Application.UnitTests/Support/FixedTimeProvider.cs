namespace Notification.Application.UnitTests.Support;

/// <summary>A clock that reports the instant it is set to, so recorded times are deterministic.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => UtcNow;
}
