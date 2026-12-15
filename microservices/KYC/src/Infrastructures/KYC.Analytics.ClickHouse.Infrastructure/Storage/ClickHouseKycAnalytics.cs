using System.Data.Common;
using ClickHouse.Client.ADO;
using ClickHouse.Client.Utility;
using KYC.Application.UseCases.Analytics.DTOs;
using KYC.Application.UseCases.Analytics.Repositories;

namespace KYC.Analytics.ClickHouse.Infrastructure.Storage;

/// <summary>
/// Answers the analytics queries from the <c>kyc_customer_events</c> fact table.
/// </summary>
/// <remarks>
/// Funnel, verification time and the breakdowns look at a <b>cohort</b>: the customers whose <c>Created</c> event lies in
/// the period. Each customer counts once, by its first decision (the earliest <c>Verified</c> or <c>Rejected</c>
/// event, whenever it happened), and its country and age band are those of its registration. Every read uses
/// <c>FINAL</c> so a redelivered event that has not been merged away yet is not counted twice.
/// </remarks>
public sealed class ClickHouseKycAnalytics(ClickHouseConnectionFactory connections, ClickHouseSchema schema) : IKycAnalytics
{
    private const string PeriodFilter =
        "occurred_on >= {from:DateTime64(3, 'UTC')} AND occurred_on < {to:DateTime64(3, 'UTC')}";

    public bool IsEnabled => true;

    /// <summary>One row per customer of the cohort: its registration attributes and its first decision ('' if none).</summary>
    private string CohortSql => $"""
        SELECT
            customer_id,
            argMinIf(country, occurred_on, event_type = 'Created') AS registered_country,
            argMinIf(age_band, occurred_on, event_type = 'Created') AS registered_age_band,
            minIf(occurred_on, event_type = 'Created') AS created_at,
            argMinIf(event_type, occurred_on, event_type IN ('Verified', 'Rejected')) AS first_decision,
            minIf(occurred_on, event_type IN ('Verified', 'Rejected')) AS decided_at
        FROM {connections.QualifiedTableName} FINAL
        WHERE customer_id IN (
            SELECT customer_id FROM {connections.QualifiedTableName}
            WHERE event_type = 'Created' AND {PeriodFilter})
        GROUP BY customer_id
        """;

    public async Task<FunnelReport> GetFunnelAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT
                count() AS registrations,
                countIf(first_decision = 'Verified') AS verified,
                countIf(first_decision = 'Rejected') AS rejected
            FROM ({CohortSql})
            """;

        var rows = await QueryAsync(sql, period, reader =>
            FunnelReport.Create(period, Int64(reader, 0), Int64(reader, 1), Int64(reader, 2)), cancellationToken);

        return rows.SingleOrDefault() ?? FunnelReport.Create(period, 0, 0, 0);
    }

    public async Task<VerificationTimeReport> GetVerificationTimeAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT
                count() AS decided,
                avg(seconds),
                quantileExact(0.5)(seconds),
                quantileExact(0.95)(seconds)
            FROM (
                SELECT dateDiff('millisecond', created_at, decided_at) / 1000.0 AS seconds
                FROM ({CohortSql})
                WHERE first_decision != '')
            """;

        var rows = await QueryAsync(sql, period, reader =>
        {
            var decided = Int64(reader, 0);
            return decided == 0
                ? new VerificationTimeReport(period.From, period.To, 0, null, null, null)
                : new VerificationTimeReport(
                    period.From, period.To, decided, Seconds(reader, 1), Seconds(reader, 2), Seconds(reader, 3));
        }, cancellationToken);

        return rows.SingleOrDefault() ?? new VerificationTimeReport(period.From, period.To, 0, null, null, null);
    }

    public Task<IReadOnlyList<DailyEventCount>> GetDailyCountsAsync(AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT toDate(occurred_on) AS day, event_type, count() AS events
            FROM {connections.QualifiedTableName} FINAL
            WHERE {PeriodFilter}
            GROUP BY day, event_type
            ORDER BY day, event_type
            """;

        return QueryAsync(sql, period, reader => new DailyEventCount(
            DateOnly.FromDateTime(Convert.ToDateTime(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)),
            reader.GetString(1),
            Int64(reader, 2)), cancellationToken);
    }

    public Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(
        AnalyticsDimension dimension, AnalyticsPeriod period, CancellationToken cancellationToken)
    {
        // Chosen from a fixed list, never from input, so it is safe to splice into the SQL.
        var column = dimension switch
        {
            AnalyticsDimension.Country => "registered_country",
            AnalyticsDimension.AgeBand => "registered_age_band",
            _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Unknown analytics dimension."),
        };

        var sql = $"""
            SELECT
                {column} AS key,
                count() AS registrations,
                countIf(first_decision = 'Verified') AS verified,
                countIf(first_decision = 'Rejected') AS rejected
            FROM ({CohortSql})
            GROUP BY key
            ORDER BY registrations DESC, key
            """;

        return QueryAsync(sql, period, reader => BreakdownRow.Create(
            reader.GetString(0), Int64(reader, 1), Int64(reader, 2), Int64(reader, 3)), cancellationToken);
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(
        string sql, AnalyticsPeriod period, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        await schema.EnsureCreatedAsync(cancellationToken);

        using var connection = connections.Create();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.AddParameter("from", period.From);
        command.AddParameter("to", period.To);

        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(map(reader));
        }

        return results;
    }

    private static long Int64(DbDataReader reader, int ordinal) =>
        Convert.ToInt64(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A duration in seconds, rounded to milliseconds; <c>null</c> for NaN (an aggregate over no rows).</summary>
    private static double? Seconds(DbDataReader reader, int ordinal)
    {
        var value = Convert.ToDouble(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
        return double.IsNaN(value) ? null : Math.Round(value, 3);
    }
}
