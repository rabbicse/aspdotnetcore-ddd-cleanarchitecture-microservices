using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace KYC.API.Tests;

/// <summary>
/// Auth on: a customer (a token without kyc:read / kyc:review) may read and change only the customer they registered,
/// its documents and their own jobs; another customer gets 403; an operator may act on any.
/// </summary>
public sealed class OwnershipTests(AuthEnabledTests.Factory factory) : IClassFixture<AuthEnabledTests.Factory>
{
    private static readonly object Ada = new { firstName = "Ada", lastName = "Lovelace", dob = "1990-05-17" };

    private static string NewUser() => $"user-{Guid.NewGuid():N}";

    private HttpClient Customer(string subject) => ClientWith(factory.Token(subject: subject));

    private HttpClient Operator(params string[] permissions) =>
        ClientWith(factory.Token(subject: NewUser(), permissions: permissions.Length == 0 ? ["kyc:read", "kyc:review"] : permissions));

    private HttpClient ClientWith(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<Guid> RegisterAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(new Uri("/api/customers", UriKind.Relative), Ada);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Uri Url(string path) => new(path, UriKind.Relative);

    #region Customer record
    [Fact]
    public async Task A_customer_registered_with_a_token_belongs_to_its_sub()
    {
        var owner = NewUser();
        using var client = Customer(owner);

        var id = await RegisterAsync(client);

        Assert.Equal(owner, factory.Aggregates[id].OwnerId);
    }

    [Fact]
    public async Task The_owner_can_read_their_customer()
    {
        var owner = NewUser();
        using var client = Customer(owner);
        var id = await RegisterAsync(client);

        using var response = await client.GetAsync(Url($"/api/customers/{id}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(owner, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ownerId").GetString());
    }

    [Fact]
    public async Task Another_customer_cannot_read_it()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var other = Customer(NewUser());

        using var response = await other.GetAsync(Url($"/api/customers/{id}"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_operator_can_read_any_customer()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var reader = Operator("kyc:read");

        using var response = await reader.GetAsync(Url($"/api/customers/{id}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_owner_can_update_their_customer_and_another_customer_cannot()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var other = Customer(NewUser());
        var update = new { firstName = "Ada", lastName = "Byron", dob = "1990-05-17" };

        using var byOther = await other.PutAsJsonAsync(Url($"/api/customers/{id}"), update);
        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);
        Assert.Equal("Lovelace", factory.Aggregates[id].Name.LastName);

        using var byOwner = await owner.PutAsJsonAsync(Url($"/api/customers/{id}"), update);
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
        Assert.Equal("Byron", factory.Aggregates[id].Name.LastName);
    }

    [Fact]
    public async Task An_operator_can_update_and_review_any_customer()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var operatorClient = Operator();

        using var update = await operatorClient.PutAsJsonAsync(
            Url($"/api/customers/{id}"), new { firstName = "Ada", lastName = "King", dob = "1990-05-17" });
        using var verify = await operatorClient.PostAsync(Url($"/api/customers/{id}/verify"), content: null);

        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
    }

    [Fact]
    public async Task A_user_has_at_most_one_customer_record()
    {
        using var client = Customer(NewUser());
        await RegisterAsync(client);

        using var second = await client.PostAsJsonAsync(Url("/api/customers"), Ada);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Two_registrations_of_one_user_at_the_same_moment_leave_one_customer_and_the_loser_gets_a_409()
    {
        // Both pass the "already have one?" check; the store's unique owner index refuses the one that saves second.
        var user = NewUser();
        using var client = Customer(user);
        factory.SimulateConcurrentRegistrationOnNextOwnerCheck();

        using var response = await PostWithKeyAsync(client, "/api/customers", Ada, $"signup-{Guid.NewGuid():N}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("already have a customer record", (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Single(factory.Aggregates.Values, customer => customer.OwnerId == user && !customer.IsDeleted);
    }

    [Fact]
    public async Task A_background_registration_that_loses_the_race_fails_for_good()
    {
        var user = NewUser();
        using var client = Customer(user);
        factory.SimulateConcurrentRegistrationOnNextOwnerCheck();

        var job = await RegisterInBackgroundAsync(client);

        using var response = await client.GetAsync(job);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Failed", body.GetProperty("status").GetString());
        Assert.Single(factory.Aggregates.Values, customer => customer.OwnerId == user && !customer.IsDeleted);
    }

    [Fact]
    public async Task A_user_whose_customer_was_deleted_can_register_again()
    {
        using var client = Customer(NewUser());
        var id = await RegisterAsync(client);
        using var operatorClient = Operator();
        using var deleted = await operatorClient.DeleteAsync(Url($"/api/customers/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        await RegisterAsync(client);
    }
    #endregion

    #region GET /api/customers/me
    [Fact]
    public async Task Me_returns_the_callers_customer()
    {
        using var client = Customer(NewUser());
        var id = await RegisterAsync(client);

        using var response = await client.GetAsync(Url("/api/customers/me"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Me_is_not_found_for_a_user_without_a_customer()
    {
        using var someoneElse = Customer(NewUser());
        await RegisterAsync(someoneElse);
        using var client = Customer(NewUser());

        using var response = await client.GetAsync(Url("/api/customers/me"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Me_is_not_found_for_an_operator_without_a_customer_of_their_own()
    {
        using var someone = Customer(NewUser());
        await RegisterAsync(someone);
        using var operatorClient = Operator();

        using var response = await operatorClient.GetAsync(Url("/api/customers/me"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Me_needs_a_token()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url("/api/customers/me"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
    #endregion

    #region Documents
    private static async Task<Guid> RequestUploadAsync(HttpClient client, Guid customerId, HttpStatusCode expected = HttpStatusCode.Created)
    {
        using var response = await client.PostAsJsonAsync(
            Url($"/api/customers/{customerId}/documents"), new { kind = "Selfie", contentType = "image/jpeg", size = 1024 });
        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.Created
            ? (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid()
            : Guid.Empty;
    }

    [Fact]
    public async Task Only_the_owner_or_an_operator_can_start_a_document_upload()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var other = Customer(NewUser());
        using var operatorClient = Operator();

        await RequestUploadAsync(owner, id);
        await RequestUploadAsync(other, id, HttpStatusCode.Forbidden);
        await RequestUploadAsync(operatorClient, id);

        Assert.Equal(2, factory.Aggregates[id].Documents.Count);
    }

    [Fact]
    public async Task Only_the_owner_or_an_operator_can_complete_an_upload_and_download_it()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        var documentId = await RequestUploadAsync(owner, id);
        factory.Documents.Put(id, documentId, 1024, "image/jpeg");
        using var other = Customer(NewUser());
        using var reader = Operator("kyc:read");

        using var completeByOther = await other.PostAsync(Url($"/api/customers/{id}/documents/{documentId}/complete"), null);
        using var completeByOwner = await owner.PostAsync(Url($"/api/customers/{id}/documents/{documentId}/complete"), null);
        Assert.Equal(HttpStatusCode.Forbidden, completeByOther.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, completeByOwner.StatusCode);

        var download = Url($"/api/customers/{id}/documents/{documentId}/download-url");
        using var byOther = await other.GetAsync(download);
        using var byOwner = await owner.GetAsync(download);
        using var byOperator = await reader.GetAsync(download);
        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byOperator.StatusCode);
    }

    [Fact]
    public async Task Another_customer_learns_nothing_about_which_documents_exist()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        using var other = Customer(NewUser());

        // An unknown document id on someone else's customer is still 403, not 404.
        using var response = await other.GetAsync(Url($"/api/customers/{id}/documents/{Guid.NewGuid()}/download-url"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
    #endregion

    #region Idempotency keys
    private static async Task<HttpResponseMessage> PostWithKeyAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(path)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Two_users_with_the_same_key_each_register_their_own_customer()
    {
        using var ada = Customer(NewUser());
        using var grace = Customer(NewUser());

        using var first = await PostWithKeyAsync(ada, "/api/customers", Ada, "signup");
        using var second = await PostWithKeyAsync(grace, "/api/customers", Ada, "signup");

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.False(second.Headers.Contains("Idempotency-Replayed"));
        Assert.NotEqual(
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(),
            (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_user_who_registered_with_a_key_and_retries_gets_the_replay_not_a_409()
    {
        using var client = Customer(NewUser());

        using var first = await PostWithKeyAsync(client, "/api/customers", Ada, "signup-retry");
        using var retry = await PostWithKeyAsync(client, "/api/customers", Ada, "signup-retry");

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(retry.Headers.Contains("Idempotency-Replayed"));
    }

    [Fact]
    public async Task Ownership_is_checked_before_a_replay()
    {
        using var owner = Customer(NewUser());
        var id = await RegisterAsync(owner);
        var selfie = new { kind = "Selfie", contentType = "image/jpeg", size = 10 };
        using var first = await PostWithKeyAsync(owner, $"/api/customers/{id}/documents", selfie, "upload-1");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var other = Customer(NewUser());

        using var response = await PostWithKeyAsync(other, $"/api/customers/{id}/documents", selfie, "upload-1");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
    #endregion

    #region Background jobs
    private static async Task<Uri> RegisterInBackgroundAsync(HttpClient client, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/api/customers/async"))
        {
            Content = JsonContent.Create(Ada),
        };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return response.Headers.Location!;
    }

    [Fact]
    public async Task The_owner_can_poll_their_job_and_the_customer_it_created_is_theirs()
    {
        var user = NewUser();
        using var client = Customer(user);
        var job = await RegisterInBackgroundAsync(client);

        using var response = await client.GetAsync(job);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Succeeded", body.GetProperty("status").GetString());
        var customerId = body.GetProperty("result").GetProperty("customerId").GetGuid();
        Assert.Equal(user, factory.Aggregates[customerId].OwnerId);
    }

    [Fact]
    public async Task Another_customer_cannot_poll_the_job_and_an_operator_can()
    {
        using var owner = Customer(NewUser());
        var job = await RegisterInBackgroundAsync(owner);
        using var other = Customer(NewUser());
        using var reader = Operator("kyc:read");

        using var byOther = await other.GetAsync(job);
        using var byOperator = await reader.GetAsync(job);

        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byOperator.StatusCode);
    }

    [Fact]
    public async Task An_idempotency_key_is_per_user()
    {
        using var first = Customer(NewUser());
        using var second = Customer(NewUser());
        var key = $"signup-{Guid.NewGuid():N}";

        var firstJob = await RegisterInBackgroundAsync(first, key);
        var firstAgain = await RegisterInBackgroundAsync(first, key);
        var secondJob = await RegisterInBackgroundAsync(second, key);

        Assert.Equal(firstJob, firstAgain);
        Assert.NotEqual(firstJob, secondJob);
    }
    #endregion
}
