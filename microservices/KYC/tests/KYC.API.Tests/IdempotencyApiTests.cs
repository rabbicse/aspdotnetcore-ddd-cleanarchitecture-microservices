using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KYC.Application.UseCases.Customers.IntegrationEvents;

namespace KYC.API.Tests;

/// <summary>
/// Retrying is safe (docs/api.md, "Idempotency"): every POST that creates something takes an Idempotency-Key (same key
/// and body: the stored answer with Idempotency-Replayed; another body: 422; the same key at the same moment: 409), and
/// state transitions repeated on a customer already in that state answer the same and publish nothing new.
/// </summary>
public sealed class IdempotencyApiTests(KycApiFactory factory) : IClassFixture<KycApiFactory>
{
    private const string Replayed = "Idempotency-Replayed";

    private readonly HttpClient _client = factory.CreateClient();

    private static object Customer(string firstName = "Ada") => new { firstName, lastName = "Lovelace", dob = "1990-05-17" };

    private static string NewKey() => $"key-{Guid.NewGuid():N}";

    private Task<HttpResponseMessage> PostAsync(string path, object? body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        return _client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static bool IsReplay(HttpResponseMessage response) =>
        response.Headers.TryGetValues(Replayed, out var values) && values.Single() == "true";

    private async Task<Guid> RegisterAsync()
    {
        using var response = await PostAsync("/api/customers", Customer(), key: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private int EventsFor<TEvent>(Guid customerId) where TEvent : CustomerIntegrationEvent =>
        factory.Outbox.OfType<TEvent>().Count(e => e.CustomerId == customerId);

    #region POST /api/customers
    [Fact]
    public async Task The_same_key_and_body_replay_the_201_with_the_same_id_and_location_and_register_once()
    {
        var key = NewKey();

        using var first = await PostAsync("/api/customers", Customer(), key);
        var customersAfterFirst = factory.Aggregates.Count;
        using var again = await PostAsync("/api/customers", Customer(), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.False(IsReplay(first));
        Assert.True(IsReplay(again));
        var id = (await JsonAsync(first)).GetProperty("id").GetGuid();
        Assert.Equal(id, (await JsonAsync(again)).GetProperty("id").GetGuid());
        Assert.Equal(first.Headers.Location, again.Headers.Location);
        Assert.Equal(customersAfterFirst, factory.Aggregates.Count);
        Assert.Equal(1, EventsFor<CustomerCreatedIntegrationEvent>(id));
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_a_422_problem_and_registers_nobody()
    {
        var key = NewKey();
        using var first = await PostAsync("/api/customers", Customer(), key);
        var customersAfterFirst = factory.Aggregates.Count;

        using var reused = await PostAsync("/api/customers", Customer("Grace"), key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("application/problem+json", reused.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Idempotency-Key", (await JsonAsync(reused)).GetProperty("detail").GetString());
        Assert.Equal(customersAfterFirst, factory.Aggregates.Count);
    }

    [Fact]
    public async Task A_key_another_request_is_storing_at_the_same_moment_is_a_409_and_nothing_is_saved()
    {
        factory.SimulateConcurrentRequestOnNextAppend();
        var eventsBefore = factory.Outbox.Count;

        using var response = await PostAsync("/api/customers", Customer(), NewKey());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("in progress", (await JsonAsync(response)).GetProperty("detail").GetString());
        // Only the other request's registration was stored (and announced); this one saved nothing.
        Assert.IsType<CustomerCreatedIntegrationEvent>(Assert.Single(factory.Outbox.Skip(eventsBefore)));
    }

    [Fact]
    public async Task Without_a_key_every_request_registers_a_customer()
    {
        var customersBefore = factory.Aggregates.Count;

        using var first = await PostAsync("/api/customers", Customer(), key: null);
        using var second = await PostAsync("/api/customers", Customer(), key: null);

        Assert.False(IsReplay(second));
        Assert.Equal(customersBefore + 2, factory.Aggregates.Count);
    }

    [Fact]
    public async Task An_over_long_key_is_a_400()
    {
        using var response = await PostAsync("/api/customers", Customer(), new string('k', 201));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await JsonAsync(response)).GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
    }
    #endregion

    #region POST /api/customers/async
    [Fact]
    public async Task A_background_registration_replays_the_same_job_id_with_the_replay_header()
    {
        var key = NewKey();

        using var first = await PostAsync("/api/customers/async", Customer(), key);
        using var again = await PostAsync("/api/customers/async", Customer(), key);

        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.False(IsReplay(first));
        Assert.True(IsReplay(again));
        Assert.Equal((await JsonAsync(first)).GetProperty("jobId").GetGuid(), (await JsonAsync(again)).GetProperty("jobId").GetGuid());
        Assert.Equal(first.Headers.Location, again.Headers.Location);
    }

    [Fact]
    public async Task A_background_registration_with_a_reused_key_and_another_body_is_a_422_and_queues_nothing()
    {
        var key = NewKey();
        using var first = await PostAsync("/api/customers/async", Customer(), key);
        var customersAfterFirst = factory.Aggregates.Count;

        using var reused = await PostAsync("/api/customers/async", Customer("Grace"), key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal(customersAfterFirst, factory.Aggregates.Count);
    }
    #endregion

    #region Documents
    private static object Selfie => new { kind = "Selfie", contentType = "image/jpeg", size = 2048 };

    [Fact]
    public async Task An_upload_request_with_the_same_key_returns_the_same_pending_document_with_a_fresh_url()
    {
        var customerId = await RegisterAsync();
        var key = NewKey();

        using var first = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key);
        using var again = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key);

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.True(IsReplay(again));
        var documentId = (await JsonAsync(first)).GetProperty("documentId").GetGuid();
        var replayed = await JsonAsync(again);
        Assert.Equal(documentId, replayed.GetProperty("documentId").GetGuid());
        Assert.EndsWith($"/documents/{documentId}?signature=upload", replayed.GetProperty("uploadUrl").GetString());
        Assert.Single(factory.Aggregates[customerId].Documents);
    }

    [Fact]
    public async Task An_upload_request_with_a_reused_key_and_another_body_is_a_422()
    {
        var customerId = await RegisterAsync();
        var key = NewKey();
        using var first = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key);

        using var reused = await PostAsync(
            $"/api/customers/{customerId}/documents", new { kind = "Selfie", contentType = "image/png", size = 2048 }, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Single(factory.Aggregates[customerId].Documents);
    }

    [Fact]
    public async Task Once_the_document_is_uploaded_a_replayed_upload_request_is_a_409_not_a_new_url()
    {
        var customerId = await RegisterAsync();
        var key = NewKey();
        using var first = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key);
        var documentId = (await JsonAsync(first)).GetProperty("documentId").GetGuid();
        factory.Documents.Put(customerId, documentId, 2048, "image/jpeg");
        using var completed = await PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null, key: null);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);

        using var again = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(factory.Aggregates[customerId].Documents);
    }

    [Fact]
    public async Task A_completion_with_the_same_key_replays_the_204_and_announces_once_and_the_key_is_bound_to_its_document()
    {
        var customerId = await RegisterAsync();
        using var upload = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key: null);
        var documentId = (await JsonAsync(upload)).GetProperty("documentId").GetGuid();
        using var other = await PostAsync($"/api/customers/{customerId}/documents", Selfie, key: null);
        var otherId = (await JsonAsync(other)).GetProperty("documentId").GetGuid();
        factory.Documents.Put(customerId, documentId, 2048, "image/jpeg");
        var key = NewKey();

        using var first = await PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null, key);
        using var again = await PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null, key);
        using var reused = await PostAsync($"/api/customers/{customerId}/documents/{otherId}/complete", null, key);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.True(IsReplay(again));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal(1, factory.Outbox.OfType<CustomerDocumentUploadedIntegrationEvent>().Count(e => e.DocumentId == documentId));
    }
    #endregion

    #region State transitions (no key needed: idempotent by state)
    [Fact]
    public async Task Verifying_twice_answers_204_both_times_and_publishes_one_event()
    {
        var id = await RegisterAsync();

        using var first = await PostAsync($"/api/customers/{id}/verify", null, key: null);
        using var again = await PostAsync($"/api/customers/{id}/verify", null, key: null);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(1, EventsFor<CustomerVerifiedIntegrationEvent>(id));
    }

    [Fact]
    public async Task Rejecting_twice_for_the_same_reason_answers_204_and_another_reason_is_a_409()
    {
        var id = await RegisterAsync();

        using var first = await PostAsync($"/api/customers/{id}/reject", new { reason = "No match" }, key: null);
        using var again = await PostAsync($"/api/customers/{id}/reject", new { reason = "No match" }, key: null);
        using var other = await PostAsync($"/api/customers/{id}/reject", new { reason = "Expired" }, key: null);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal(1, EventsFor<CustomerRejectedIntegrationEvent>(id));
    }

    [Fact]
    public async Task Deleting_twice_answers_204_both_times_and_publishes_one_event()
    {
        var id = await RegisterAsync();

        using var first = await _client.DeleteAsync(new Uri($"/api/customers/{id}", UriKind.Relative));
        using var again = await _client.DeleteAsync(new Uri($"/api/customers/{id}", UriKind.Relative));
        using var unknown = await _client.DeleteAsync(new Uri($"/api/customers/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(1, EventsFor<CustomerDeletedIntegrationEvent>(id));
    }

    [Fact]
    public async Task Repeating_an_update_with_the_same_details_keeps_a_verified_customer_verified_and_publishes_nothing()
    {
        var id = await RegisterAsync();
        var details = new { firstName = "Grace", lastName = "Hopper", dob = "1985-12-09" };
        using var update = await _client.PutAsJsonAsync(new Uri($"/api/customers/{id}", UriKind.Relative), details);
        using var verify = await PostAsync($"/api/customers/{id}/verify", null, key: null);

        using var again = await _client.PutAsJsonAsync(new Uri($"/api/customers/{id}", UriKind.Relative), details);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(KYC.Domain.Enums.KYCStatus.Verified, factory.Aggregates[id].Status);
        Assert.Equal(1, EventsFor<CustomerUpdatedIntegrationEvent>(id));
    }
    #endregion
}
