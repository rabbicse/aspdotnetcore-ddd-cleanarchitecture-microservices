using Screening.Domain.SeedWork;

namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// How long Screening keeps the name it screened (personal data): <see cref="Retention"/> after the check
/// (<see cref="ScreeningCheck.ScreenedOnUtc"/>), 30 days by default. After that the name is erased
/// (<see cref="ScreeningCheck.ForgetName"/>) and the check keeps everything else: outcome, reason code, ids, times, the
/// matched sanctions entry id and the score.
/// </summary>
/// <remarks>
/// Nothing needs the name once the check is decided: a later version of the customer's details is screened with the
/// name of its own event, and transfer screening only asks whether the customer's latest check is flagged. The purge job
/// loads candidates in batches (<c>screened_name IS NOT NULL AND screened_on_utc &lt; <see cref="ErasableBefore"/></c>,
/// <see cref="IScreeningCheckRepository.ListHoldingNameScreenedBeforeAsync"/>) and erases each through
/// <see cref="ScreeningCheck.ForgetNameIfDue"/>, so <see cref="IsDue"/> is the one decision; the filter only has to
/// select the same checks, which a test asserts on the same rows.
/// </remarks>
public sealed class NameRetentionPolicy
{
    /// <summary>The retention when none is configured: 30 days.</summary>
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(30);

    /// <exception cref="DomainException"><paramref name="retention"/> is not positive.</exception>
    public NameRetentionPolicy(TimeSpan retention)
    {
        if (retention <= TimeSpan.Zero)
        {
            throw new DomainException("The retention of screened names must be positive.");
        }

        Retention = retention;
    }

    /// <summary>The 30-day policy.</summary>
    public static NameRetentionPolicy Default { get; } = new(DefaultRetention);

    /// <summary>How long a screened name is kept after the check.</summary>
    public TimeSpan Retention { get; }

    /// <summary>Checks screened before this moment have kept their name long enough: <paramref name="now"/> − <see cref="Retention"/>.</summary>
    public DateTime ErasableBefore(DateTime now)
    {
        var utc = now.Kind == DateTimeKind.Local ? now.ToUniversalTime() : DateTime.SpecifyKind(now, DateTimeKind.Utc);
        return utc - Retention;
    }

    /// <summary>Whether <paramref name="check"/> still holds a name it has kept for longer than <see cref="Retention"/>.</summary>
    public bool IsDue(ScreeningCheck check, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.ScreenedName is not null && check.ScreenedOnUtc < ErasableBefore(now);
    }
}
