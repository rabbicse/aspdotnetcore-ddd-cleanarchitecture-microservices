using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.Commands;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.API.Tests;

/// <summary>
/// The sanctions admin API and the search endpoints (SQLite; the index is tests/Shared/DatabaseBackedSearch.cs).
/// POST follows docs/idempotency.md; PUT and DELETE are safe to repeat.
/// </summary>
public class SanctionsApiTests(ScreeningAPIFactory factory) : IClassFixture<ScreeningAPIFactory>
{
    private static object Body(string fullName = "Anna Watchlist", string[]? aliases = null) =>
        new { fullName, aliases = aliases ?? ["Ann Watchlist"], listSource = "DEMO", program = "DEMO-FICTIONAL" };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, object body, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/sanctions", UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task The_seeded_demo_list_is_listed()
    {
        using var client = factory.CreateClient();

        var entries = await client.GetFromJsonAsync<EntryBody[]>(new Uri("/api/sanctions", UriKind.Relative));

        Assert.NotNull(entries);
        Assert.Contains(entries, entry => entry.Id == DemoSanctions.IvanSanctioned && entry.FullName == "Ivan Sanctioned" && entry.IsActive);
        Assert.Contains(entries, entry => entry.FullName == "Victor Frozen-Assets" && entry.Aliases.Contains("Viktor Frozenassets"));
    }

    [Fact]
    public async Task A_post_without_an_idempotency_key_is_400()
    {
        using var client = factory.CreateClient();

        using var response = await PostAsync(client, Body(), key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Idempotency-Key", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_one_word_name_is_400()
    {
        using var client = factory.CreateClient();

        using var response = await PostAsync(client, Body("Anna"), Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_post_creates_the_entry_and_the_same_key_and_body_replays_it()
    {
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();

        using var first = await PostAsync(client, Body("Carla Replay"), key);
        using var again = await PostAsync(client, Body("Carla Replay"), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.False(first.Headers.Contains("Idempotency-Replayed"));
        var created = await first.Content.ReadFromJsonAsync<EntryBody>();
        Assert.Equal($"/api/sanctions/{created!.Id}", first.Headers.Location?.OriginalString);
        Assert.Equal(1, created.Version);

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal("true", again.Headers.GetValues("Idempotency-Replayed").Single());
        Assert.Equal(created.Id, (await again.Content.ReadFromJsonAsync<EntryBody>())!.Id);

        var entries = await client.GetFromJsonAsync<EntryBody[]>(new Uri("/api/sanctions", UriKind.Relative));
        Assert.Single(entries!, entry => entry.FullName == "Carla Replay");
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_422()
    {
        using var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        using var first = await PostAsync(client, Body("Dora First"), key);

        using var other = await PostAsync(client, Body("Dora Second"), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Equal("application/problem+json", other.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_key_still_in_flight_is_409_with_retry_after()
    {
        var key = Guid.NewGuid().ToString();
        var hash = IdempotencyKeys.Hash(new
        {
            FullName = "Erik Inflight", Aliases = (IReadOnlyList<string>)["Ann Watchlist"], ListSource = "DEMO", Program = (string?)"DEMO-FICTIONAL",
        });
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
            db.Add(IdempotencyRecord.InFlight(
                IdempotencyKeys.Scope(CreateSanctionsEntryCommand.Operation, "anonymous", key), hash, DateTime.UtcNow, TimeSpan.FromHours(24)));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        using var response = await PostAsync(client, Body("Erik Inflight"), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("Retry-After").Single());
    }

    [Fact]
    public async Task Put_replaces_the_names_and_repeating_it_changes_nothing()
    {
        using var client = factory.CreateClient();
        using var created = await PostAsync(client, Body("Fiona Update"), Guid.NewGuid().ToString());
        var id = (await created.Content.ReadFromJsonAsync<EntryBody>())!.Id;
        var update = new { fullName = "Fiona Updated", aliases = Array.Empty<string>(), listSource = "DEMO", program = (string?)null };

        using var first = await client.PutAsJsonAsync(new Uri($"/api/sanctions/{id}", UriKind.Relative), update);
        using var again = await client.PutAsJsonAsync(new Uri($"/api/sanctions/{id}", UriKind.Relative), update);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(2, (await first.Content.ReadFromJsonAsync<EntryBody>())!.Version);
        Assert.Equal(2, (await again.Content.ReadFromJsonAsync<EntryBody>())!.Version);
        using var missing = await client.PutAsJsonAsync(new Uri($"/api/sanctions/{Guid.NewGuid()}", UriKind.Relative), update);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Delete_removes_softly_and_repeating_it_is_still_204()
    {
        using var client = factory.CreateClient();
        using var created = await PostAsync(client, Body("Gina Remove"), Guid.NewGuid().ToString());
        var id = (await created.Content.ReadFromJsonAsync<EntryBody>())!.Id;

        using var first = await client.DeleteAsync(new Uri($"/api/sanctions/{id}", UriKind.Relative));
        using var again = await client.DeleteAsync(new Uri($"/api/sanctions/{id}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var entry = await client.GetFromJsonAsync<EntryBody>(new Uri($"/api/sanctions/{id}", UriKind.Relative));
        Assert.False(entry!.IsActive);
        Assert.Equal(2, entry.Version);
        var active = await client.GetFromJsonAsync<EntryBody[]>(new Uri("/api/sanctions", UriKind.Relative));
        Assert.DoesNotContain(active!, e => e.Id == id);
        var all = await client.GetFromJsonAsync<EntryBody[]>(new Uri("/api/sanctions?includeRemoved=true", UriKind.Relative));
        Assert.Contains(all!, e => e.Id == id);

        using var putRemoved = await client.PutAsJsonAsync(
            new Uri($"/api/sanctions/{id}", UriKind.Relative), new { fullName = "Gina Back", listSource = "DEMO" });
        Assert.Equal(HttpStatusCode.Conflict, putRemoved.StatusCode);
    }

    [Fact]
    public async Task The_sanctions_lookup_searches_the_index_and_503s_when_it_is_down()
    {
        using var client = factory.CreateClient();

        var results = await client.GetFromJsonAsync<SearchBody>(new Uri("/api/sanctions/search?q=embargo", UriKind.Relative));
        Assert.Contains(results!.Hits, hit => hit.Entry.Id == DemoSanctions.OlgaEmbargo);

        using var empty = await client.GetAsync(new Uri("/api/sanctions/search?q=", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        factory.Sanctions.Unavailable = true;
        try
        {
            using var down = await client.GetAsync(new Uri("/api/sanctions/search?q=embargo", UriKind.Relative));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        }
        finally
        {
            factory.Sanctions.Unavailable = false;
        }
    }

    [Fact]
    public async Task Checks_are_searched_by_outcome_and_never_show_the_name()
    {
        var flagged = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), Guid.NewGuid(), ScreenedName.From("Mallory", "Watchlist"), DemoSanctions.Candidates,
            Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
            db.Add(flagged);
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri($"/api/screenings/search?q={flagged.CustomerId}&outcome=flagged", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("mallory", text, StringComparison.OrdinalIgnoreCase);
        var page = await response.Content.ReadFromJsonAsync<CheckPage>();
        var item = Assert.Single(page!.Items);
        Assert.Equal(flagged.Id, item.Id);
        Assert.Equal(DemoSanctions.MalloryWatchlist, item.MatchedSanctionsEntryId);
        Assert.Equal(1.0, item.MatchScore);

        using var bad = await client.GetAsync(new Uri("/api/screenings/search?outcome=Maybe", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private sealed record EntryBody(Guid Id, string FullName, string[] Aliases, string ListSource, string? Program, bool IsActive, long Version);

    private sealed record HitBody(EntryBody Entry, double? Score);

    private sealed record SearchBody(long Total, HitBody[] Hits);

    private sealed record CheckItem(Guid Id, string Status, Guid? MatchedSanctionsEntryId, double? MatchScore);

    private sealed record CheckPage(long Total, int Page, int PageSize, CheckItem[] Items);
}
