using System.Data;
using System.Data.Common;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.ValueObjects;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KYC.Write.Infrastructure.EventSourcing.Import;

/// <summary>
/// The one-off import of the customers that lived in the relational write database before ADR 0006. The migration
/// <c>EventSourcedCustomers</c> renamed their tables to <see cref="CustomersTable"/> and <see cref="DocumentsTable"/>.
/// For each row it compares the state the customer's stream rehydrates to (the old side log may have it complete, in
/// part or not at all) with the row; when they differ it appends one <see cref="CustomerImportedDomainEvent"/> with the
/// row's full state at the stream's current revision. Then it reserves the owner of every live customer. Running it
/// again changes nothing; the imported events are published as nothing.
/// </summary>
public sealed partial class LegacyCustomerImport(
    ApplicationDbContext db,
    IEventStreamStore store,
    CustomerEventSerializer serializer,
    CustomerStreamReader reader,
    OwnerReservations reservations,
    TimeProvider clock,
    ILogger<LegacyCustomerImport> logger)
{
    public const string CustomersTable = "legacy_customers";
    public const string DocumentsTable = "legacy_customer_documents";

    private const int MaxAttempts = 3;

    /// <summary>Imports what is missing. A database without the legacy tables has nothing to import.</summary>
    public async Task<LegacyImportResult> RunAsync(CancellationToken cancellationToken)
    {
        var rows = await ReadLegacyAsync(cancellationToken).ConfigureAwait(false);
        if (rows is null)
        {
            LogNoTables(logger);
            return new LegacyImportResult(0, 0, 0);
        }

        int imported = 0, unchanged = 0, reserved = 0;
        foreach (var row in rows)
        {
            if (await ImportAsync(row, cancellationToken).ConfigureAwait(false))
            {
                imported++;
            }
            else
            {
                unchanged++;
            }

            if (row is { IsDeleted: false, OwnerId: { } owner }
                && await reservations.HolderAsync(owner, cancellationToken).ConfigureAwait(false) != row.Id)
            {
                try
                {
                    await reservations.ReserveAsync(owner, row.Id, cancellationToken).ConfigureAwait(false);
                    reserved++;
                }
                catch (OwnerAlreadyHasCustomerException)
                {
                    // The relational index allowed one live customer per owner: another live one is newer than this row.
                    LogOwnerHeld(logger, row.Id);
                }
            }
        }

        LogDone(logger, rows.Count, imported, unchanged, reserved);
        return new LegacyImportResult(imported, unchanged, reserved);
    }

    private async Task<bool> ImportAsync(CustomerImportedDomainEvent target, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (current, events) = await reader.LoadWithEventsAsync(target.Id, cancellationToken).ConfigureAwait(false);
            if (current is not null && Matches(current, target))
            {
                return false;
            }

            var expected = events.Count == 0 ? ExpectedRevision.NoStream : events[^1].Revision;
            var importedEvent = target with { OccurredOn = clock.GetUtcNow().UtcDateTime };
            try
            {
                await store.AppendAsync(
                    CustomerStreams.Customer(target.Id), expected,
                    [serializer.Serialize(importedEvent, EventMetadata.Capture([]))], cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (WrongExpectedRevisionException) when (attempt < MaxAttempts)
            {
                // Changed meanwhile (another replica imports too): compare again.
            }
        }
    }

    /// <summary>Whether the rehydrated customer already has the row's state.</summary>
    public static bool Matches(Customer customer, CustomerImportedDomainEvent row) =>
        customer.Name.FirstName == row.FirstName
        && customer.Name.LastName == row.LastName
        && customer.DateOfBirth.Value == row.Dob
        && customer.Address == row.Address
        && customer.Status == row.Status
        && customer.RejectionReason == row.RejectionReason
        && customer.IsDeleted == row.IsDeleted
        && customer.OwnerId == row.OwnerId
        && SameInstant(customer.DetailsChangedAt, row.DetailsChangedAt)
        && customer.Documents.Count == row.Documents.Count
        && customer.Documents.Zip(row.Documents).All(pair =>
            pair.First.Id == pair.Second.DocumentId
            && pair.First.Kind == pair.Second.Kind
            && pair.First.ContentType == pair.Second.ContentType
            && pair.First.Size == pair.Second.Size
            && pair.First.Status == pair.Second.Status
            && SameInstant(pair.First.RequestedAt, pair.Second.RequestedAt)
            && SameInstant(pair.First.UploadedAt, pair.Second.UploadedAt));

    // The databases keep microseconds (PostgreSQL) or 100 ns (SQL Server); events keep ticks.
    private static bool SameInstant(DateTime? a, DateTime? b) =>
        a is null || b is null ? a is null && b is null : Math.Abs((a.Value - b.Value).TotalMilliseconds) < 1;

    private async Task<IReadOnlyList<CustomerImportedDomainEvent>?> ReadLegacyAsync(CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (!await TableExistsAsync(connection, CustomersTable, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var documents = new Dictionary<Guid, List<ImportedDocument>>();
            if (await TableExistsAsync(connection, DocumentsTable, cancellationToken).ConfigureAwait(false))
            {
                await using var command = connection.CreateCommand();
                command.CommandText =
                    $"""SELECT "Id", "CustomerId", "Kind", "ContentType", "Size", "Status", "RequestedAt", "UploadedAt" FROM "{DocumentsTable}" ORDER BY "RequestedAt", "Id" """;
                await using var read = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await read.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var customerId = read.GetGuid(1);
                    if (!documents.TryGetValue(customerId, out var list))
                    {
                        documents[customerId] = list = [];
                    }

                    list.Add(new ImportedDocument(
                        read.GetGuid(0),
                        Enum.Parse<DocumentKind>(read.GetString(2)),
                        read.GetString(3),
                        read.GetInt64(4),
                        Enum.Parse<DocumentStatus>(read.GetString(5)),
                        Utc(read.GetDateTime(6)),
                        read.IsDBNull(7) ? null : Utc(read.GetDateTime(7))));
                }
            }

            var customers = new List<CustomerImportedDomainEvent>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    $"""SELECT "Id", "FirstName", "LastName", "Dob", "Address_Street", "Address_City", "Address_State", "Address_Country", "Address_ZipCode", "Status", "RejectionReason", "IsDeleted", "OwnerId", "DetailsChangedAt" FROM "{CustomersTable}" ORDER BY "Id" """;
                await using var read = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await read.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = read.GetGuid(0);
                    customers.Add(new CustomerImportedDomainEvent(
                        id,
                        read.GetString(1),
                        read.GetString(2),
                        DateOnly.FromDateTime(read.GetFieldValue<DateTime>(3)),
                        new Address(Text(read, 4), Text(read, 5), Text(read, 6), Text(read, 7), Text(read, 8)),
                        Enum.Parse<KYCStatus>(read.GetString(9)),
                        read.IsDBNull(10) ? null : read.GetString(10),
                        read.GetBoolean(11),
                        read.IsDBNull(12) ? null : read.GetString(12),
                        read.IsDBNull(13) ? null : Utc(read.GetDateTime(13)),
                        documents.GetValueOrDefault(id) ?? [],
                        clock.GetUtcNow().UtcDateTime));
                }
            }

            return customers;
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> TableExistsAsync(DbConnection connection, string table, CancellationToken cancellationToken)
    {
        // information_schema works on PostgreSQL and SQL Server; SQLite (tests) has sqlite_master.
        await using var command = connection.CreateCommand();
        var isSqlite = connection.GetType().Name.Contains("Sqlite", StringComparison.Ordinal);
        command.CommandText = isSqlite
            ? "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name"
            : "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = @name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static string Text(DbDataReader read, int ordinal) => read.IsDBNull(ordinal) ? string.Empty : read.GetString(ordinal);

    private static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Legacy customer import: no legacy tables, nothing to import")]
    private static partial void LogNoTables(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Legacy customer import: {Rows} rows, {Imported} imported, {Unchanged} already in their streams, {Reserved} owners reserved")]
    private static partial void LogDone(ILogger logger, int rows, int imported, int unchanged, int reserved);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Legacy customer import: the owner of customer {CustomerId} is held by another live customer")]
    private static partial void LogOwnerHeld(ILogger logger, Guid customerId);
}

/// <summary>What an import run did.</summary>
public sealed record LegacyImportResult(int Imported, int Unchanged, int OwnersReserved);
