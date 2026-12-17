using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Queries;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.API.Tests;

public sealed class CustomersApiTests(KycApiFactory factory) : IClassFixture<KycApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static object ValidCustomer(string firstName = "Ada", string lastName = "Lovelace") => new
    {
        firstName,
        lastName,
        dob = "1990-05-17",
        customerAddress = new
        {
            street = "12 St James's Square",
            city = "London",
            state = "England",
            country = "United Kingdom",
            zipCode = "SW1Y 4JH"
        }
    };

    /// <summary>Asserts the status code and, on mismatch, puts the response body in the failure message.</summary>
    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Fail($"Expected HTTP {(int)expected} {expected} but got {(int)response.StatusCode} {response.StatusCode}. Body: {body}");
        }
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private async Task<Guid> RegisterAsync(string firstName = "Ada", string lastName = "Lovelace")
    {
        var response = await _client.PostAsJsonAsync("/api/customers", ValidCustomer(firstName, lastName));
        await AssertStatusAsync(HttpStatusCode.Created, response);

        var created = await response.Content.ReadFromJsonAsync<CreatedCustomerResponse>();
        Assert.NotNull(created);
        return created.Id;
    }

    #region POST /api/customers
    [Fact]
    public async Task Registering_a_customer_returns_201_with_its_id_and_a_location()
    {
        var response = await _client.PostAsJsonAsync("/api/customers", ValidCustomer());

        await AssertStatusAsync(HttpStatusCode.Created, response);
        var created = await response.Content.ReadFromJsonAsync<CreatedCustomerResponse>();
        Assert.NotNull(created);
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.EndsWith($"/{created.Id}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task A_registered_customer_can_be_fetched_by_id()
    {
        var id = await RegisterAsync("Grace", "Hopper");

        var response = await _client.GetAsync($"/api/customers/{id}");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var customer = await ReadJsonAsync(response);
        Assert.Equal(id, customer.GetProperty("id").GetGuid());
        Assert.Equal("Grace", customer.GetProperty("firstName").GetString());
        Assert.Equal("Hopper", customer.GetProperty("lastName").GetString());
        Assert.Equal("Grace Hopper", customer.GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task The_registration_is_announced_to_other_services()
    {
        using var isolated = new KycApiFactory();
        using var client = isolated.CreateClient();

        var response = await client.PostAsJsonAsync("/api/customers", ValidCustomer());
        var created = await response.Content.ReadFromJsonAsync<CreatedCustomerResponse>();

        Assert.NotNull(created);
        var announced = Assert.IsType<CustomerCreatedIntegrationEvent>(Assert.Single(isolated.Outbox));
        Assert.Equal(created.Id, announced.CustomerId);
    }

    [Fact]
    public async Task Every_lifecycle_step_is_announced_in_order()
    {
        using var isolated = new KycApiFactory();
        using var client = isolated.CreateClient();

        var response = await client.PostAsJsonAsync("/api/customers", ValidCustomer());
        var created = await response.Content.ReadFromJsonAsync<CreatedCustomerResponse>();
        await client.PostAsync($"/api/customers/{created!.Id}/verify", null);
        await client.DeleteAsync($"/api/customers/{created.Id}");

        Assert.Collection(isolated.Outbox,
            e => Assert.IsType<CustomerCreatedIntegrationEvent>(e),
            e => Assert.IsType<CustomerVerifiedIntegrationEvent>(e),
            e => Assert.IsType<CustomerDeletedIntegrationEvent>(e));
    }
    #endregion

    #region Validation
    [Fact]
    public async Task A_blank_first_name_returns_400_problem_details_naming_the_field()
    {
        var response = await _client.PostAsJsonAsync("/api/customers", ValidCustomer(firstName: ""));

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJsonAsync(response);
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.True(problem.GetProperty("errors").EnumerateObject().Any(error =>
            error.Name.Equals("FirstName", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task A_date_of_birth_in_the_future_returns_400_problem_details_naming_the_field()
    {
        var request = new { firstName = "Ada", lastName = "Lovelace", dob = "2999-01-01" };

        var response = await _client.PostAsJsonAsync("/api/customers", request);

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJsonAsync(response);
        Assert.True(problem.GetProperty("errors").EnumerateObject().Any(error =>
            error.Name.Equals("Dob", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task A_name_that_is_too_long_returns_400()
    {
        var response = await _client.PostAsJsonAsync("/api/customers", ValidCustomer(lastName: new string('x', 101)));

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
    }

    [Fact]
    public async Task Malformed_json_returns_400()
    {
        using var content = new StringContent("{ this is not json", System.Text.Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/customers", content);

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
    }

    [Fact]
    public async Task A_non_json_content_type_returns_415()
    {
        using var content = new StringContent("firstName=Ada", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");

        var response = await _client.PostAsync("/api/customers", content);

        await AssertStatusAsync(HttpStatusCode.UnsupportedMediaType, response);
    }

    [Fact]
    public async Task An_invalid_request_registers_nothing()
    {
        using var isolated = new KycApiFactory();
        using var client = isolated.CreateClient();

        await client.PostAsJsonAsync("/api/customers", ValidCustomer(firstName: ""));

        Assert.Empty(isolated.Customers);
    }
    #endregion

    #region GET
    [Fact]
    public async Task An_unknown_id_returns_404_problem_details()
    {
        var response = await _client.GetAsync($"/api/customers/{Guid.NewGuid()}");

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJsonAsync(response);
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task With_auth_off_a_customer_has_no_owner_and_anyone_may_register_several()
    {
        var first = await RegisterAsync();
        var second = await RegisterAsync();

        Assert.Null(factory.Aggregates[first].OwnerId);
        Assert.Null(factory.Aggregates[second].OwnerId);
        var customer = await ReadJsonAsync(await _client.GetAsync($"/api/customers/{first}"));
        Assert.False(customer.TryGetProperty("ownerId", out var owner) && owner.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task With_auth_off_there_is_no_me()
    {
        await RegisterAsync();

        var response = await _client.GetAsync("/api/customers/me");

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task An_id_that_is_not_a_guid_does_not_match_a_route()
    {
        var response = await _client.GetAsync("/api/customers/not-a-guid");

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task The_list_contains_every_registered_customer()
    {
        var first = await RegisterAsync("Ada", "Lovelace");
        var second = await RegisterAsync("Grace", "Hopper");

        var response = await _client.GetAsync($"/api/customers?pageSize={GetAllCustomerQuery.MaxPageSize}");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var page = await ReadJsonAsync(response);
        var ids = page.GetProperty("items").EnumerateArray().Select(customer => customer.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(first, ids);
        Assert.Contains(second, ids);
    }

    [Fact]
    public async Task The_list_is_a_page_with_its_metadata_and_the_documented_defaults()
    {
        var response = await _client.GetAsync("/api/customers");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var body = await ReadJsonAsync(response);
        Assert.Equal(JsonValueKind.Object, body.ValueKind);
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(20, body.GetProperty("pageSize").GetInt32());
        Assert.True(body.GetProperty("total").GetInt64() >= 0);
        Assert.Equal(JsonValueKind.Array, body.GetProperty("items").ValueKind);
    }

    [Fact]
    public async Task The_list_is_paged_without_repeating_or_skipping_a_customer()
    {
        // An isolated factory, so the total is exactly what this test registered.
        await using var isolated = new KycApiFactory();
        using var client = isolated.CreateClient();
        var registered = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var created = await client.PostAsJsonAsync("/api/customers", ValidCustomer("Ann", $"Paged{i}"));
            await AssertStatusAsync(HttpStatusCode.Created, created);
            registered.Add((await created.Content.ReadFromJsonAsync<CreatedCustomerResponse>())!.Id);
        }

        var seen = new List<Guid>();
        foreach (var number in new[] { 1, 2, 3 })
        {
            var page = await ReadJsonAsync(await client.GetAsync($"/api/customers?page={number}&pageSize=2"));
            Assert.Equal(5, page.GetProperty("total").GetInt64());
            Assert.Equal(number, page.GetProperty("page").GetInt32());
            Assert.Equal(2, page.GetProperty("pageSize").GetInt32());
            var items = page.GetProperty("items").EnumerateArray().Select(customer => customer.GetProperty("id").GetGuid()).ToList();
            Assert.Equal(number < 3 ? 2 : 1, items.Count);
            seen.AddRange(items);
        }

        Assert.Equal(registered.Order(), seen.Order());
        Assert.Equal(seen.Count, seen.Distinct().Count());

        var pastTheEnd = await ReadJsonAsync(await client.GetAsync("/api/customers?page=4&pageSize=2"));
        Assert.Empty(pastTheEnd.GetProperty("items").EnumerateArray());
        Assert.Equal(5, pastTheEnd.GetProperty("total").GetInt64());
    }

    [Theory]
    [InlineData("/api/customers?page=0", "Page")]
    [InlineData("/api/customers?page=-1", "Page")]
    [InlineData("/api/customers?page=100001", "Page")]
    [InlineData("/api/customers?pageSize=0", "PageSize")]
    [InlineData("/api/customers?pageSize=101", "PageSize")]
    [InlineData("/api/customers?page=abc", "page")]
    public async Task Invalid_list_parameters_return_400_naming_the_field(string url, string field)
    {
        var response = await _client.GetAsync(url);

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJsonAsync(response);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"Expected an error for {field}.");
    }

    [Fact]
    public async Task The_largest_allowed_page_size_is_accepted()
    {
        var response = await _client.GetAsync($"/api/customers?page={GetAllCustomerQuery.MaxPage}&pageSize={GetAllCustomerQuery.MaxPageSize}");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        Assert.Empty((await ReadJsonAsync(response)).GetProperty("items").EnumerateArray());
    }
    #endregion

    #region Verification lifecycle
    private async Task<string> StatusOfAsync(Guid id)
    {
        var response = await _client.GetAsync($"/api/customers/{id}");
        await AssertStatusAsync(HttpStatusCode.OK, response);
        return (await ReadJsonAsync(response)).GetProperty("status").GetString()!;
    }

    [Fact]
    public async Task A_new_customer_is_pending()
    {
        var id = await RegisterAsync();

        Assert.Equal("Pending", await StatusOfAsync(id));
    }

    [Fact]
    public async Task A_pending_customer_can_be_verified()
    {
        var id = await RegisterAsync();

        var response = await _client.PostAsync($"/api/customers/{id}/verify", content: null);

        await AssertStatusAsync(HttpStatusCode.NoContent, response);
        Assert.Equal("Verified", await StatusOfAsync(id));
    }

    [Fact]
    public async Task Verifying_a_rejected_customer_returns_409_with_the_domain_message()
    {
        var id = await RegisterAsync();
        await _client.PostAsJsonAsync($"/api/customers/{id}/reject", new { reason = "No match" });

        var response = await _client.PostAsync($"/api/customers/{id}/verify", content: null);

        await AssertStatusAsync(HttpStatusCode.Conflict, response);
        var problem = await ReadJsonAsync(response);
        Assert.Contains("pending", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_pending_customer_can_be_rejected_with_a_reason()
    {
        var id = await RegisterAsync();

        var response = await _client.PostAsJsonAsync($"/api/customers/{id}/reject", new { reason = "Documents do not match" });

        await AssertStatusAsync(HttpStatusCode.NoContent, response);
        var customer = await ReadJsonAsync(await _client.GetAsync($"/api/customers/{id}"));
        Assert.Equal("Rejected", customer.GetProperty("status").GetString());
        Assert.Equal("Documents do not match", customer.GetProperty("rejectionReason").GetString());
    }

    [Fact]
    public async Task A_rejection_without_a_reason_returns_400()
    {
        var id = await RegisterAsync();

        var response = await _client.PostAsJsonAsync($"/api/customers/{id}/reject", new { reason = "" });

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Equal("Pending", await StatusOfAsync(id));
    }

    [Fact]
    public async Task Verifying_or_rejecting_an_unknown_customer_returns_404()
    {
        var unknown = Guid.NewGuid();

        await AssertStatusAsync(HttpStatusCode.NotFound, await _client.PostAsync($"/api/customers/{unknown}/verify", content: null));
        await AssertStatusAsync(
            HttpStatusCode.NotFound,
            await _client.PostAsJsonAsync($"/api/customers/{unknown}/reject", new { reason = "No" }));
    }

    [Fact]
    public async Task Updating_a_verified_customer_sends_it_back_to_pending()
    {
        var id = await RegisterAsync();
        await _client.PostAsync($"/api/customers/{id}/verify", content: null);

        var response = await _client.PutAsJsonAsync($"/api/customers/{id}", ValidCustomer("Grace", "Hopper"));

        await AssertStatusAsync(HttpStatusCode.NoContent, response);
        var customer = await ReadJsonAsync(await _client.GetAsync($"/api/customers/{id}"));
        Assert.Equal("Pending", customer.GetProperty("status").GetString());
        Assert.Equal("Grace", customer.GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task An_invalid_update_returns_400_and_changes_nothing()
    {
        var id = await RegisterAsync();

        var response = await _client.PutAsJsonAsync($"/api/customers/{id}", ValidCustomer(firstName: ""));

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        var customer = await ReadJsonAsync(await _client.GetAsync($"/api/customers/{id}"));
        Assert.Equal("Ada", customer.GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task Updating_an_unknown_customer_returns_404()
    {
        var response = await _client.PutAsJsonAsync($"/api/customers/{Guid.NewGuid()}", ValidCustomer());

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task A_deleted_customer_disappears_and_cannot_be_changed()
    {
        var id = await RegisterAsync();

        await AssertStatusAsync(HttpStatusCode.NoContent, await _client.DeleteAsync($"/api/customers/{id}"));

        await AssertStatusAsync(HttpStatusCode.NotFound, await _client.GetAsync($"/api/customers/{id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, await _client.PostAsync($"/api/customers/{id}/verify", content: null));
        await AssertStatusAsync(HttpStatusCode.NotFound, await _client.PutAsJsonAsync($"/api/customers/{id}", ValidCustomer()));
    }
    #endregion

    #region Background registration (POST /api/customers/async, GET /api/jobs/{id})
    private InMemoryJobs Jobs => factory.Services.GetRequiredService<InMemoryJobs>();

    private async Task<HttpResponseMessage> PostAsyncRegistration(object body, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/customers/async")
        {
            Content = JsonContent.Create(body)
        };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task A_background_registration_returns_202_with_the_job_location_and_the_job_reports_the_customer()
    {
        var response = await PostAsyncRegistration(ValidCustomer("Grace", "Hopper"));

        await AssertStatusAsync(HttpStatusCode.Accepted, response);
        var jobId = (await ReadJsonAsync(response)).GetProperty("jobId").GetGuid();
        Assert.Equal($"/api/jobs/{jobId}", response.Headers.Location?.AbsolutePath, ignoreCase: true);

        var jobResponse = await _client.GetAsync(response.Headers.Location);
        await AssertStatusAsync(HttpStatusCode.OK, jobResponse);
        var job = await ReadJsonAsync(jobResponse);
        Assert.Equal(jobId, job.GetProperty("id").GetGuid());
        Assert.Equal("customers.create.v1", job.GetProperty("kind").GetString());
        Assert.Equal("Succeeded", job.GetProperty("status").GetString());
        Assert.Equal(1, job.GetProperty("attempts").GetInt32());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind);

        var customerId = job.GetProperty("result").GetProperty("customerId").GetGuid();
        var customer = await ReadJsonAsync(await _client.GetAsync($"/api/customers/{customerId}"));
        Assert.Equal("Grace", customer.GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task Repeating_a_background_registration_with_the_same_idempotency_key_returns_the_same_job()
    {
        var key = $"register-{Guid.NewGuid()}";

        var first = await PostAsyncRegistration(ValidCustomer("Katherine", "Johnson"), key);
        var aggregatesAfterFirst = factory.Aggregates.Count;
        var second = await PostAsyncRegistration(ValidCustomer("Katherine", "Johnson"), key);

        await AssertStatusAsync(HttpStatusCode.Accepted, first);
        await AssertStatusAsync(HttpStatusCode.Accepted, second);
        Assert.Equal(
            (await ReadJsonAsync(first)).GetProperty("jobId").GetGuid(),
            (await ReadJsonAsync(second)).GetProperty("jobId").GetGuid());
        Assert.Equal(aggregatesAfterFirst, factory.Aggregates.Count);
    }

    [Fact]
    public async Task An_invalid_background_registration_returns_400_and_queues_nothing()
    {
        var queuedBefore = Jobs.Count;

        var response = await PostAsyncRegistration(ValidCustomer(firstName: ""));

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True((await ReadJsonAsync(response)).GetProperty("errors").TryGetProperty("FirstName", out _));
        Assert.Equal(queuedBefore, Jobs.Count);
    }

    [Fact]
    public async Task An_over_long_idempotency_key_returns_400()
    {
        var response = await PostAsyncRegistration(ValidCustomer(), new string('k', 201));

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.True((await ReadJsonAsync(response)).GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
    }

    [Fact]
    public async Task An_unknown_job_returns_404_problem_details()
    {
        var response = await _client.GetAsync($"/api/jobs/{Guid.NewGuid()}");

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_old_job_status_route_redirects_permanently_to_the_jobs_resource()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = Guid.NewGuid();

        var response = await client.GetAsync($"/api/customers/jobs/{id}");

        await AssertStatusAsync(HttpStatusCode.PermanentRedirect, response);
        Assert.Equal($"/api/jobs/{id}", response.Headers.Location?.OriginalString, ignoreCase: true);
    }
    #endregion

    #region GET /api/customers/search
    [Fact]
    public async Task Search_finds_customers_by_name_with_paging_metadata()
    {
        var id = await RegisterAsync("Grace", "Hopperson");

        var response = await _client.GetAsync("/api/customers/search?q=hopperson");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var body = await ReadJsonAsync(response);
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(20, body.GetProperty("pageSize").GetInt32());
        Assert.True(body.GetProperty("total").GetInt64() >= 1);
        var hit = body.GetProperty("hits").EnumerateArray().Single(h => h.GetProperty("id").GetGuid() == id);
        Assert.Equal("Grace Hopperson", hit.GetProperty("fullName").GetString());
        Assert.Equal("Pending", hit.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Search_filters_by_status_ignoring_its_casing_and_pages_the_hits()
    {
        using var isolated = new KycApiFactory();
        using var client = isolated.CreateClient();
        foreach (var lastName in new[] { "Searchable", "Searchable", "Searchable" })
        {
            await AssertStatusAsync(HttpStatusCode.Created,
                await client.PostAsJsonAsync("/api/customers", ValidCustomer("Ann", lastName)));
        }

        var verifiedId = isolated.Customers.Keys.First();
        await AssertStatusAsync(HttpStatusCode.NoContent, await client.PostAsync($"/api/customers/{verifiedId}/verify", content: null));

        var verified = await ReadJsonAsync(await client.GetAsync("/api/customers/search?q=searchable&status=verified"));
        Assert.Equal(1, verified.GetProperty("total").GetInt64());
        Assert.Equal(verifiedId, verified.GetProperty("hits")[0].GetProperty("id").GetGuid());

        var secondPage = await ReadJsonAsync(await client.GetAsync("/api/customers/search?q=searchable&page=2&pageSize=2"));
        Assert.Equal(3, secondPage.GetProperty("total").GetInt64());
        Assert.Equal(1, secondPage.GetProperty("hits").GetArrayLength());
    }

    [Fact]
    public async Task Search_with_no_match_returns_an_empty_page_not_404()
    {
        var response = await _client.GetAsync("/api/customers/search?q=nobody-has-this-name");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var body = await ReadJsonAsync(response);
        Assert.Equal(0, body.GetProperty("total").GetInt64());
        Assert.Equal(0, body.GetProperty("hits").GetArrayLength());
    }

    [Theory]
    [InlineData("/api/customers/search", "Query")]
    [InlineData("/api/customers/search?q=", "Query")]
    [InlineData("/api/customers/search?q=ada&page=0", "Page")]
    [InlineData("/api/customers/search?q=ada&pageSize=0", "PageSize")]
    [InlineData("/api/customers/search?q=ada&pageSize=101", "PageSize")]
    [InlineData("/api/customers/search?q=ada&status=Approved", "Status")]
    public async Task Invalid_search_parameters_return_400_naming_the_field(string url, string field)
    {
        var response = await _client.GetAsync(url);

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), $"Expected an error for {field}: {body}");
    }

    [Fact]
    public async Task A_query_longer_than_100_characters_returns_400()
    {
        var response = await _client.GetAsync($"/api/customers/search?q={new string('a', 101)}");

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
    }

    [Fact]
    public async Task Search_returns_503_when_the_search_engine_is_down()
    {
        using var isolated = new KycApiFactory();
        isolated.Search.Unavailable = true;
        using var client = isolated.CreateClient();

        var response = await client.GetAsync("/api/customers/search?q=ada");

        await AssertStatusAsync(HttpStatusCode.ServiceUnavailable, response);
    }
    #endregion

    #region Documents
    private async Task<(Guid CustomerId, Guid DocumentId, JsonElement Upload)> RequestUploadAsync(
        long size = 1234, string contentType = "image/jpeg", string kind = "IdentityDocument")
    {
        var customerId = await RegisterAsync();
        var response = await _client.PostAsJsonAsync(
            $"/api/customers/{customerId}/documents", new { kind, contentType, size });
        await AssertStatusAsync(HttpStatusCode.Created, response);

        var upload = await ReadJsonAsync(response);
        return (customerId, upload.GetProperty("documentId").GetGuid(), upload);
    }

    [Fact]
    public async Task Requesting_an_upload_returns_201_with_a_presigned_url_and_the_signed_headers()
    {
        var (customerId, documentId, upload) = await RequestUploadAsync(contentType: "image/png");

        var url = upload.GetProperty("uploadUrl").GetString();
        Assert.Equal($"{FakeDocumentStorage.BaseUrl}customers/{customerId}/documents/{documentId}?signature=upload", url);
        Assert.Equal("image/png", upload.GetProperty("headers").GetProperty("Content-Type").GetString());
        Assert.True(upload.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task A_requested_document_is_pending_and_not_announced()
    {
        var (customerId, documentId, _) = await RequestUploadAsync();

        var document = Assert.Single(factory.Aggregates[customerId].Documents);
        Assert.Equal(documentId, document.Id);
        Assert.Equal(Domain.Enums.DocumentStatus.Pending, document.Status);
        Assert.DoesNotContain(factory.Outbox, e => e is CustomerDocumentUploadedIntegrationEvent u && u.DocumentId == documentId);
    }

    [Theory]
    [InlineData("Passport", "image/jpeg", 100)]
    [InlineData("1", "image/jpeg", 100)]
    [InlineData("Selfie", "image/gif", 100)]
    [InlineData("Selfie", "image/jpeg", 0)]
    [InlineData("Selfie", "image/jpeg", 10 * 1024 * 1024 + 1)]
    public async Task A_disallowed_kind_type_or_size_returns_400(string kind, string contentType, long size)
    {
        var customerId = await RegisterAsync();

        var response = await _client.PostAsJsonAsync($"/api/customers/{customerId}/documents", new { kind, contentType, size });

        await AssertStatusAsync(HttpStatusCode.BadRequest, response);
        Assert.Empty(factory.Aggregates[customerId].Documents);
    }

    [Fact]
    public async Task Requesting_an_upload_for_an_unknown_customer_returns_404()
    {
        var response = await _client.PostAsJsonAsync(
            $"/api/customers/{Guid.NewGuid()}/documents", new { kind = "Selfie", contentType = "image/jpeg", size = 10 });

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task Completing_an_upload_marks_it_uploaded_announces_it_and_makes_it_downloadable()
    {
        var (customerId, documentId, _) = await RequestUploadAsync(size: 2048, contentType: "application/pdf", kind: "proofOfAddress");
        factory.Documents.Put(customerId, documentId, 2048, "application/pdf");

        var response = await _client.PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null);

        await AssertStatusAsync(HttpStatusCode.NoContent, response);
        var announced = Assert.Single(factory.Outbox.OfType<CustomerDocumentUploadedIntegrationEvent>(), e => e.DocumentId == documentId);
        Assert.Equal(customerId, announced.CustomerId);
        Assert.Equal("ProofOfAddress", announced.Kind);

        var customer = await _client.GetFromJsonAsync<JsonElement>($"/api/customers/{customerId}");
        var listed = Assert.Single(customer.GetProperty("documents").EnumerateArray());
        Assert.Equal(documentId, listed.GetProperty("documentId").GetGuid());
        Assert.Equal("ProofOfAddress", listed.GetProperty("kind").GetString());

        var download = await _client.GetAsync($"/api/customers/{customerId}/documents/{documentId}/download-url");
        await AssertStatusAsync(HttpStatusCode.OK, download);
        Assert.EndsWith($"customers/{customerId}/documents/{documentId}?signature=download",
            (await ReadJsonAsync(download)).GetProperty("url").GetString());
    }

    [Fact]
    public async Task Completing_twice_is_harmless_and_announces_once()
    {
        var (customerId, documentId, _) = await RequestUploadAsync();
        factory.Documents.Put(customerId, documentId, 1234, "image/jpeg");

        await AssertStatusAsync(HttpStatusCode.NoContent,
            await _client.PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null));
        await AssertStatusAsync(HttpStatusCode.NoContent,
            await _client.PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null));

        Assert.Single(factory.Outbox.OfType<CustomerDocumentUploadedIntegrationEvent>(), e => e.DocumentId == documentId);
    }

    [Fact]
    public async Task Completing_before_the_file_is_uploaded_returns_409()
    {
        var (customerId, documentId, _) = await RequestUploadAsync();

        var response = await _client.PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null);

        await AssertStatusAsync(HttpStatusCode.Conflict, response);
    }

    [Fact]
    public async Task A_file_that_differs_from_the_declaration_returns_409_and_is_deleted()
    {
        var (customerId, documentId, _) = await RequestUploadAsync(size: 1234, contentType: "image/jpeg");
        factory.Documents.Put(customerId, documentId, 9999, "text/html");

        var response = await _client.PostAsync($"/api/customers/{customerId}/documents/{documentId}/complete", null);

        await AssertStatusAsync(HttpStatusCode.Conflict, response);
        Assert.False(factory.Documents.Objects.ContainsKey(
            Application.Abstractions.Documents.DocumentObjectKeys.For(customerId, documentId)));
        Assert.Equal(Domain.Enums.DocumentStatus.Pending, factory.Aggregates[customerId].Documents.Single().Status);
    }

    [Fact]
    public async Task Completing_an_unknown_document_returns_404()
    {
        var customerId = await RegisterAsync();

        var response = await _client.PostAsync($"/api/customers/{customerId}/documents/{Guid.NewGuid()}/complete", null);

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task A_pending_document_has_no_download_url()
    {
        var (customerId, documentId, _) = await RequestUploadAsync();

        var response = await _client.GetAsync($"/api/customers/{customerId}/documents/{documentId}/download-url");

        await AssertStatusAsync(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task Without_document_storage_the_document_endpoints_return_503_and_change_nothing()
    {
        await using var isolated = new KycApiFactory();
        isolated.Documents.IsAvailable = false;
        using var client = isolated.CreateClient();
        var registered = await client.PostAsJsonAsync("/api/customers", ValidCustomer());
        var customerId = (await registered.Content.ReadFromJsonAsync<CreatedCustomerResponse>())!.Id;

        var response = await client.PostAsJsonAsync(
            $"/api/customers/{customerId}/documents", new { kind = "Selfie", contentType = "image/jpeg", size = 10 });

        await AssertStatusAsync(HttpStatusCode.ServiceUnavailable, response);
        Assert.Empty(isolated.Aggregates[customerId].Documents);
    }
    #endregion

    #region Platform
    [Fact]
    public async Task The_liveness_probe_reports_healthy()
    {
        var response = await _client.GetAsync("/health/live");

        await AssertStatusAsync(HttpStatusCode.OK, response);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_customer_endpoints()
    {
        var response = await _client.GetAsync("/openapi/v1.json");

        await AssertStatusAsync(HttpStatusCode.OK, response);
        var document = await ReadJsonAsync(response);
        var paths = document.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToList();
        Assert.Contains(paths, path => path.Equals("/api/Customers", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(paths, path => path.Equals("/api/Customers/{id}", StringComparison.OrdinalIgnoreCase));
    }
    #endregion
}
