using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Wallet.Infrastructure.Sharding.Resharding;

/// <summary>
/// Small SQL helpers of <see cref="ReshardRunner"/>: one statement (or one transaction) per call through PgBouncer in
/// transaction mode, so nothing relies on session state. <c>bypass</c> runs the statements in a transaction with
/// <c>SET LOCAL wallet.reshard = 'on'</c>: the tool's own changes pass the fence it put up.
/// </summary>
[SuppressMessage("Security", "CA2100", Justification = "Identifiers come from the EF model and the tool's own names, never from input.")]
internal static class ReshardSql
{
    /// <param name="transaction">Run in an explicit transaction (for <c>SET LOCAL</c>); implied by <paramref name="bypass"/>.</param>
    public static async Task<int> ExecuteAsync(
        string connectionString, string sql, CancellationToken cancellationToken, Action<NpgsqlParameterCollection>? parameters = null,
        bool bypass = false, bool transaction = false)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!bypass && !transaction)
        {
            await using var plain = new NpgsqlCommand(sql, connection);
            parameters?.Invoke(plain.Parameters);
            return await plain.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var explicitTransaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (bypass)
        {
            await using var set = new NpgsqlCommand("SET LOCAL wallet.reshard = 'on'", connection, explicitTransaction);
            await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = new NpgsqlCommand(sql, connection, explicitTransaction);
        parameters?.Invoke(command.Parameters);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await explicitTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return rows;
    }

    public static async Task<T?> ScalarAsync<T>(
        string connectionString, string sql, CancellationToken cancellationToken, Action<NpgsqlParameterCollection>? parameters = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        parameters?.Invoke(command.Parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? default : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
    }

    public static async Task<List<T>> QueryAsync<T>(
        string connectionString, string sql, Func<NpgsqlDataReader, T> read, CancellationToken cancellationToken,
        Action<NpgsqlParameterCollection>? parameters = null, bool utc = false, bool bypass = false)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (bypass)
        {
            await using var set = new NpgsqlCommand("SET LOCAL wallet.reshard = 'on'", connection, transaction);
            await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (utc)
        {
            // Row text (checksums) must not depend on a server's settings.
            await using var set = new NpgsqlCommand("SET LOCAL TimeZone = 'UTC'; SET LOCAL DateStyle = 'ISO, MDY'; SET LOCAL extra_float_digits = 3", connection, transaction);
            await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        parameters?.Invoke(command.Parameters);
        var rows = new List<T>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(read(reader));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return rows;
    }

    /// <summary>The virtual shards as a <c>smallint[]</c> parameter <c>@m</c>.</summary>
    public static Action<NpgsqlParameterCollection> Shards(IReadOnlyList<int> virtualShards, Action<NpgsqlParameterCollection>? more = null) =>
        parameters =>
        {
            parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = virtualShards.Select(value => (short)value).ToArray() });
            more?.Invoke(parameters);
        };

    /// <summary>A literal list for a publication's row filter: <c>32,33,34</c>.</summary>
    public static string Literal(IReadOnlyList<int> virtualShards) =>
        string.Join(",", virtualShards.Select(value => value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// A libpq connection string (what <c>CREATE SUBSCRIPTION</c> takes) from an Npgsql one: host, port, dbname, user,
    /// password, each quoted.
    /// </summary>
    public static string Conninfo(string npgsqlConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(npgsqlConnectionString);
        var parts = new StringBuilder();
        Add("host", builder.Host);
        Add("port", builder.Port.ToString(CultureInfo.InvariantCulture));
        Add("dbname", builder.Database);
        Add("user", builder.Username);
        Add("password", builder.Password);
        return parts.ToString().TrimEnd();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                parts.Append(key).Append("='").Append(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)).Append("' ");
            }
        }
    }

    /// <summary>A string literal for SQL (<c>'...'</c>, quotes doubled).</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
