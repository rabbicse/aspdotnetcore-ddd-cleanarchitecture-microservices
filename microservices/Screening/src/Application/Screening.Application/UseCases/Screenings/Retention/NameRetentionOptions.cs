using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Retention;

/// <summary>
/// The purge of screened names (configuration section <c>NameRetention</c>): every <see cref="Interval"/>, the names of
/// checks older than <see cref="Retention"/> are erased in batches of <see cref="BatchSize"/>.
/// </summary>
public sealed class NameRetentionOptions
{
    public const string SectionName = "NameRetention";

    /// <summary>Runs the purge in this host (on in Screening.API; off in Testing).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How long a name is kept after its check (default 30 days, <see cref="NameRetentionPolicy.DefaultRetention"/>).</summary>
    public TimeSpan Retention { get; set; } = NameRetentionPolicy.DefaultRetention;

    /// <summary>The pause between two runs (default 1 hour), so a name outlives its retention by at most about this.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Checks erased per statement (default 500): short transactions, small CDC bursts.</summary>
    public int BatchSize { get; set; } = 500;
}
