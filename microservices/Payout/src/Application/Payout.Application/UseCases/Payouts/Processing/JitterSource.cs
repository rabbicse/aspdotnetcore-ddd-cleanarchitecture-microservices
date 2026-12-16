namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>Random numbers for the retry jitter. Tests replace it with a fixed sequence.</summary>
public class JitterSource
{
    /// <summary>A uniform random number in <c>[0, 1)</c>.</summary>
    public virtual double NextSample() => Random.Shared.NextDouble();
}
