using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.EventSourcing.Import;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The one-off import (ADR 0006): customers of the renamed relational tables get a stream that rehydrates to their row,
/// whatever the old side log wrote; a second run changes nothing; live owners are reserved.
/// </summary>
public sealed class LegacyCustomerImportTests : IAsyncLifetime
{
    private static readonly Guid Complete = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Missing = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid Partial = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid Deleted = Guid.Parse("10000000-0000-4000-8000-000000000004");
    private static readonly Guid Document = Guid.Parse("20000000-0000-4000-8000-000000000001");

    private EventSourcedWriteSide _side = null!;

    public async Task InitializeAsync() => _side = await EventSourcedWriteSide.CreateAsync();

    public async Task DisposeAsync() => await _side.DisposeAsync();

    private async Task CreateLegacyTablesAsync()
    {
        await using var scope = _side.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE "legacy_customers" ("Id" TEXT NOT NULL PRIMARY KEY, "FirstName" TEXT NOT NULL, "LastName" TEXT NOT NULL,
              "Dob" TEXT NOT NULL, "Address_Street" TEXT NOT NULL, "Address_City" TEXT NOT NULL, "Address_State" TEXT NOT NULL,
              "Address_Country" TEXT NOT NULL, "Address_ZipCode" TEXT NOT NULL, "Status" TEXT NOT NULL, "RejectionReason" TEXT NULL,
              "IsDeleted" INTEGER NOT NULL, "OwnerId" TEXT NULL, "DetailsChangedAt" TEXT NULL);
            CREATE TABLE "legacy_customer_documents" ("Id" TEXT NOT NULL PRIMARY KEY, "CustomerId" TEXT NOT NULL, "Kind" TEXT NOT NULL,
              "ContentType" TEXT NOT NULL, "Size" INTEGER NOT NULL, "Status" TEXT NOT NULL, "RequestedAt" TEXT NOT NULL, "UploadedAt" TEXT NULL);
            """);

        // SQLite keeps Guids as upper-case text (Microsoft.Data.Sqlite's default), dates as ISO text.
        foreach (var (id, status, reason, deleted, owner) in new[]
                 {
                     (Complete, "Verified", (string?)null, 0, (string?)"user-a"),
                     (Missing, "Rejected", "Blurry", 0, "user-b"),
                     (Partial, "Verified", null, 0, "user-c"),
                     (Deleted, "Pending", null, 1, "user-d"),
                 })
        {
            await db.Database.ExecuteSqlRawAsync(
                """INSERT INTO "legacy_customers" VALUES ({0}, 'Ada', 'Lovelace', '1990-05-17', '1 Main St', 'London', '', 'UK', 'N1', {1}, {2}, {3}, {4}, '2026-12-15 10:00:00')""",
                id.ToString().ToUpperInvariant(), status, reason!, deleted, owner!);
        }

        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "legacy_customer_documents" VALUES ({0}, {1}, 'Selfie', 'image/png', 42, 'Uploaded', '2026-12-15 11:00:00', '2026-12-15 11:05:00')""",
            Document.ToString().ToUpperInvariant(), Missing.ToString().ToUpperInvariant());
    }

    private async Task<LegacyImportResult> ImportAsync()
    {
        await using var scope = _side.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LegacyCustomerImport>().RunAsync(CancellationToken.None);
    }

    /// <summary>What the old side log wrote: the complete history of one customer, part of another's.</summary>
    private async Task WriteOldSideLogAsync()
    {
        var serializer = new CustomerEventSerializer();
        var at = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var address = new KYC.Domain.ValueObjects.Address("1 Main St", "London", "", "UK", "N1");
        foreach (var id in new[] { Complete, Partial })
        {
            // The side log's registrations did not carry the owner.
            await _side.Store.AppendAsync(CustomerStreams.Customer(id), ExpectedRevision.NoStream,
                [serializer.Serialize(new CustomerCreatedDomainEvent(id, "Ada", "Lovelace", new DateOnly(1990, 5, 17), address, at,
                    id == Complete ? "user-a" : null), new EventMetadata())], CancellationToken.None);
        }

        await _side.Store.AppendAsync(CustomerStreams.Customer(Complete), 0,
            [serializer.Serialize(new CustomerVerifiedDomainEvent(Complete, at.AddHours(1), "user-a"), new EventMetadata())],
            CancellationToken.None);
    }

    [Fact]
    public async Task Without_legacy_tables_there_is_nothing_to_import()
    {
        Assert.Equal(new LegacyImportResult(0, 0, 0), await ImportAsync());
    }

    [Fact]
    public async Task Every_row_ends_up_in_a_stream_that_rehydrates_to_it_and_a_second_run_changes_nothing()
    {
        await CreateLegacyTablesAsync();
        await WriteOldSideLogAsync();

        var first = await ImportAsync();
        var eventsAfterFirst = _side.Store.All.Count;
        var second = await ImportAsync();

        Assert.Equal(3, first.Imported); // missing, partial (no owner in the side log), deleted
        Assert.Equal(1, first.Unchanged); // complete
        Assert.Equal(new LegacyImportResult(0, 4, 0), second);
        Assert.Equal(eventsAfterFirst, _side.Store.All.Count);

        var missing = (await _side.LoadAsync(Missing))!;
        Assert.Equal(KYCStatus.Rejected, missing.Status);
        Assert.Equal("Blurry", missing.RejectionReason);
        Assert.Equal("user-b", missing.OwnerId);
        Assert.Equal(DocumentStatus.Uploaded, Assert.Single(missing.Documents).Status);
        Assert.Equal(new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc), missing.DetailsChangedAt);

        var partial = (await _side.LoadAsync(Partial))!;
        Assert.Equal(KYCStatus.Verified, partial.Status);
        Assert.Equal("user-c", partial.OwnerId);
        Assert.Equal(2, (await _side.Store.ReadStreamAsync(CustomerStreams.Customer(Partial), CancellationToken.None)).Count);

        Assert.True((await _side.LoadAsync(Deleted))!.IsDeleted);
        Assert.Equal(1, (await _side.LoadAsync(Complete))!.Version);
    }

    [Fact]
    public async Task Live_owners_are_reserved_and_a_deleted_customers_owner_is_free()
    {
        await CreateLegacyTablesAsync();

        var result = await ImportAsync();

        Assert.Equal(3, result.OwnersReserved);
        await using var scope = _side.Services.CreateAsyncScope();
        var reservations = scope.ServiceProvider.GetRequiredService<OwnerReservations>();
        Assert.Equal(Missing, await reservations.HolderAsync("user-b", CancellationToken.None));
        Assert.Null(await reservations.HolderAsync("user-d", CancellationToken.None));
        Assert.Equal(0, (await ImportAsync()).OwnersReserved);
    }
}
