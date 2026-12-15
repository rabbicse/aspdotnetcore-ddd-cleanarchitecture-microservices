using System.Diagnostics;

namespace KYC.Application.Abstractions;

/// <summary>
/// The names under which KYC's own telemetry is emitted. Both are plain .NET (<c>System.Diagnostics</c>): code that
/// records telemetry needs no OpenTelemetry package; the observability infrastructure subscribes to these names.
/// </summary>
public static class KycDiagnostics
{
    /// <summary>The <see cref="System.Diagnostics.ActivitySource"/> of KYC's custom spans.</summary>
    public const string ActivitySourceName = "KYC";

    /// <summary>The <see cref="System.Diagnostics.Metrics.Meter"/> of KYC's custom metrics.</summary>
    public const string MeterName = "KYC";

    /// <summary>Starts KYC's custom spans. Creating an activity costs nothing unless a listener samples it.</summary>
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
