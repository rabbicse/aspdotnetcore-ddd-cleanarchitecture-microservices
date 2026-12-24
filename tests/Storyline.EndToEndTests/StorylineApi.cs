using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Storyline.EndToEndTests;

/// <summary>
/// HTTP access to every service of the storyline, plus helpers for its eventually consistent parts. Services talk to
/// each other only through Kafka, so every outcome that crosses a service is awaited by polling, never by a fixed sleep.
/// </summary>
public sealed class StorylineApi : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Onboarding: KYC → Screening → KYC → Wallet (three Kafka hops and two outbox relays).</summary>
    public static readonly TimeSpan OnboardingPatience = TimeSpan.FromSeconds(120);

    /// <summary>A transfer saga (Wallet → Screening → Wallet) or a top-up (Wallet → Partners' card gateway → Wallet).</summary>
    public static readonly TimeSpan SagaPatience = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A withdrawal saga: Wallet → Payout → Partners' fake bank → Payout (each attempt two more Kafka hops; retries
    /// with backoff for FLAKY- references; a lost answer waits Payout:Processor:BankTimeout, 30 s, before it is
    /// asked again) → Wallet.
    /// </summary>
    public static readonly TimeSpan PayoutPatience = TimeSpan.FromSeconds(240);

    /// <summary>An email: the service's outbox → Kafka → Notification → SMTP → message sandbox.</summary>
    public static readonly TimeSpan EmailPatience = TimeSpan.FromSeconds(90);

    public StorylineApi()
    {
        Kyc = Client(StorylineEnvironment.Kyc);
        // Wallet may read a standby (ha overlay): send back the newest X-Read-After so reads see this client's writes.
        Wallet = new HttpClient(new ReadYourWritesHandler(new HttpClientHandler()))
        {
            BaseAddress = StorylineEnvironment.Wallet,
            Timeout = TimeSpan.FromSeconds(30),
        };
        Screening = Client(StorylineEnvironment.Screening);
        Payout = Client(StorylineEnvironment.Payout);
        Sandbox = Client(StorylineEnvironment.Sandbox);
        Accounting = Client(StorylineEnvironment.Accounting);
    }

    public HttpClient Kyc { get; }

    public HttpClient Wallet { get; }

    public HttpClient Screening { get; }

    public HttpClient Payout { get; }

    public HttpClient Sandbox { get; }

    public HttpClient Accounting { get; }

    public void Dispose()
    {
        Kyc.Dispose();
        Wallet.Dispose();
        Screening.Dispose();
        Payout.Dispose();
        Sandbox.Dispose();
        Accounting.Dispose();
    }

    private static HttpClient Client(Uri baseAddress) => new() { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };

    // ---- KYC ----

    public async Task<Guid> RegisterAsync(string firstName, string lastName)
    {
        var response = await Kyc.PostAsJsonAsync("api/customers", new
        {
            firstName,
            lastName,
            dob = "1990-05-17",
            customerAddress = new { street = "1 Road", city = "Dhaka", country = "Bangladesh", zipCode = "1207" },
        });
        await ExpectStatusAsync(response, HttpStatusCode.Created, $"register {firstName} {lastName}");

        using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return created.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Waits until KYC has decided the customer (Screening's result turned Pending into Verified or Rejected).</summary>
    public Task<CustomerDto> WaitForDecisionAsync(Guid customerId) =>
        EventuallyAsync(
            async () =>
            {
                var customer = await GetOrNullAsync<CustomerDto>(Kyc, $"api/customers/{customerId}");
                return customer?.Status is "Verified" or "Rejected" ? customer : null;
            },
            OnboardingPatience,
            $"KYC to verify or reject customer {customerId}");

    // ---- Wallet ----

    public Task<WalletDto> WaitForWalletAsync(Guid customerId) =>
        EventuallyAsync(
            () => GetOrNullAsync<WalletDto>(Wallet, $"api/wallets?customerId={customerId}"),
            OnboardingPatience,
            $"a wallet to be opened for customer {customerId}");

    public async Task<HttpStatusCode> WalletLookupStatusAsync(Guid customerId)
    {
        using var response = await Wallet.GetAsync($"api/wallets?customerId={customerId}");
        return response.StatusCode;
    }

    public async Task<WalletDto> GetWalletAsync(Guid walletId) =>
        await GetAsync<WalletDto>(Wallet, $"api/wallets/{walletId}");

    public async Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid walletId) =>
        await GetAsync<List<LedgerEntryDto>>(Wallet, $"api/wallets/{walletId}/ledger?limit=500");

    /// <summary>A wallet's transfers, sent and received (<c>GET /api/wallets/{id}/transfers</c>), newest first.</summary>
    public async Task<IReadOnlyList<TransferDto>> GetTransfersOfAsync(Guid walletId) =>
        await GetAsync<List<TransferDto>>(Wallet, $"api/wallets/{walletId}/transfers?limit=500");

    /// <summary>Polls the wallet until <paramref name="done"/> holds (a change another shard or service made).</summary>
    public Task<WalletDto> WaitForWalletStateAsync(Guid walletId, Func<WalletDto, bool> done, string description) =>
        EventuallyAsync(
            async () => await GetOrNullAsync<WalletDto>(Wallet, $"api/wallets/{walletId}") is { } wallet && done(wallet) ? wallet : null,
            SagaPatience,
            description);

    /// <summary>A money-moving POST with an <c>Idempotency-Key</c> (a new one unless <paramref name="key"/> is given).</summary>
    public async Task<HttpResponseMessage> PostWithKeyAsync(string path, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await Wallet.SendAsync(request);
    }

    /// <summary>
    /// Requests a top-up (<c>202 Pending</c>) and waits until Wallet has credited it: the card is charged
    /// asynchronously, Wallet -> Kafka -> Partners (fake card gateway) -> Kafka -> Wallet.Worker.
    /// </summary>
    public async Task<TopUpDto> TopUpAsync(Guid walletId, long amount)
    {
        using var response = await PostWithKeyAsync($"api/wallets/{walletId}/top-ups", new { amount });
        await ExpectStatusAsync(response, HttpStatusCode.Accepted, $"top up wallet {walletId}");
        var accepted = await ReadAsync<TopUpAcceptedDto>(response);
        Assert.Equal("Pending", accepted.Status);
        var topUp = await WaitForTopUpAsync(accepted.TopUpId);
        Assert.True(topUp.Status == "Completed", $"top-up {accepted.TopUpId}: expected Completed, got {topUp}");
        return topUp;
    }

    public Task<TopUpDto> WaitForTopUpAsync(Guid topUpId) =>
        EventuallyAsync(
            async () =>
            {
                var topUp = await GetAsync<TopUpDto>(Wallet, $"api/top-ups/{topUpId}");
                return topUp.Status == "Pending" ? null : topUp;
            },
            SagaPatience,
            $"top-up {topUpId} to be credited or declined");

    /// <summary>Starts a transfer and checks the <c>202 Screening</c> answer; the outcome comes later.</summary>
    public async Task<Guid> StartTransferAsync(Guid fromWalletId, Guid toWalletId, long amount)
    {
        using var response = await PostWithKeyAsync("api/transfers", new { fromWalletId, toWalletId, amount });
        await ExpectStatusAsync(response, HttpStatusCode.Accepted, $"transfer {amount} from {fromWalletId}");
        var accepted = await ReadAsync<TransferDto>(response);
        Assert.Equal("Screening", accepted.Status);
        return accepted.TransferId;
    }

    public async Task<TransferDto> GetTransferAsync(Guid transferId) =>
        await GetAsync<TransferDto>(Wallet, $"api/transfers/{transferId}");

    public Task<TransferDto> WaitForTransferAsync(Guid transferId) =>
        EventuallyAsync(
            async () =>
            {
                // Settling: cleared and debited, the credit leg (wallet.transfer-legs) not answered yet.
                var transfer = await GetTransferAsync(transferId);
                return transfer.Status is "Screening" or "Settling" ? null : transfer;
            },
            SagaPatience,
            $"transfer {transferId} to be completed or rejected");

    /// <summary>Starts a withdrawal and checks the <c>202 PayoutPending</c> answer; the outcome comes later.</summary>
    public async Task<Guid> StartWithdrawalAsync(Guid walletId, long amount, string bankAccountRef)
    {
        using var response = await PostWithKeyAsync("api/withdrawals", new { walletId, amount, bankAccountRef });
        await ExpectStatusAsync(response, HttpStatusCode.Accepted, $"withdraw {amount} from {walletId}");
        var accepted = await ReadAsync<WithdrawalDto>(response);
        Assert.Equal("PayoutPending", accepted.Status);
        return accepted.WithdrawalId;
    }

    public Task<WithdrawalDto> WaitForWithdrawalAsync(Guid withdrawalId) =>
        EventuallyAsync(
            async () =>
            {
                var withdrawal = await GetAsync<WithdrawalDto>(Wallet, $"api/withdrawals/{withdrawalId}");
                return withdrawal.Status == "PayoutPending" ? null : withdrawal;
            },
            PayoutPatience,
            $"withdrawal {withdrawalId} to be paid out or to fail");

    // ---- Screening and Payout (read APIs) ----

    public Task<ScreeningCheckDto> WaitForScreeningAsync(string query, Func<ScreeningCheckDto, bool> match, string description) =>
        EventuallyAsync(
            async () => (await GetOrNullAsync<List<ScreeningCheckDto>>(Screening, $"api/screenings?{query}"))?.FirstOrDefault(match),
            SagaPatience,
            description);

    public async Task<PayoutDto> GetPayoutAsync(Guid withdrawalId) =>
        await GetAsync<PayoutDto>(Payout, $"api/payouts?withdrawalId={withdrawalId}");

    // ---- Message sandbox (the customers' inboxes) ----

    public static string EmailOf(Guid customerId) => $"customer-{customerId:D}@wallet.example";

    /// <summary>Waits for an email to the customer that matches <paramref name="match"/>.</summary>
    public Task<MessageDto> WaitForEmailAsync(Guid customerId, Func<MessageDto, bool> match, string description) =>
        EventuallyAsync(
            async () =>
            {
                var inbox = await GetOrNullAsync<MessageListDto>(
                    Sandbox, $"api/messages?to={Uri.EscapeDataString(EmailOf(customerId))}&channel=email");
                return inbox?.Items.FirstOrDefault(match);
            },
            EmailPatience,
            $"an email to {EmailOf(customerId)}: {description}");

    /// <summary>Waits for the email that refers to one operation (its text carries "Reference: {id}").</summary>
    public Task<MessageDto> WaitForEmailAboutAsync(Guid customerId, Guid reference, string subjectPart) =>
        WaitForEmailAsync(
            customerId,
            message => message.Text.Contains($"Reference: {reference:D}", StringComparison.OrdinalIgnoreCase)
                       && message.Subject.Contains(subjectPart, StringComparison.Ordinal),
            $"\"{subjectPart}\" about {reference}");

    // ---- Accounting ----

    /// <summary>The journal entries posted for one business id (top-up, transfer or withdrawal id).</summary>
    public async Task<IReadOnlyList<JournalEntryDto>> GetJournalEntriesAsync(Guid sourceId) =>
        (await GetAsync<JournalEntryPageDto>(Accounting, $"api/journal-entries?sourceId={sourceId}&pageSize=200")).Items;

    /// <summary>Waits until the entries posted for <paramref name="sourceId"/> include every one of <paramref name="kinds"/>.</summary>
    public Task<IReadOnlyList<JournalEntryDto>> WaitForJournalEntriesAsync(Guid sourceId, params string[] kinds) =>
        EventuallyAsync<IReadOnlyList<JournalEntryDto>>(
            async () =>
            {
                var entries = await GetJournalEntriesAsync(sourceId);
                return kinds.All(kind => entries.Any(entry => entry.Kind == kind)) ? entries : null;
            },
            SagaPatience,
            $"journal entries {string.Join(", ", kinds)} for {sourceId}");

    public Task<TrialBalanceDto> GetTrialBalanceAsync() => GetAsync<TrialBalanceDto>(Accounting, "api/trial-balance");

    public Task<ReconciliationDto> GetReconciliationAsync() => GetAsync<ReconciliationDto>(Accounting, "api/reconciliation");

    // ---- Plumbing ----

    private static async Task<T> GetAsync<T>(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        await ExpectStatusAsync(response, HttpStatusCode.OK, $"GET {client.BaseAddress}{path.TrimStart('/')}");
        return await ReadAsync<T>(response);
    }

    /// <summary>The body of a <c>200</c>, or null for any other status (not there yet).</summary>
    private static async Task<T?> GetOrNullAsync<T>(HttpClient client, string path)
        where T : class
    {
        using var response = await client.GetAsync(path);
        return response.StatusCode == HttpStatusCode.OK ? await ReadAsync<T>(response) : null;
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(Json);
        Assert.NotNull(value);
        return value;
    }

    /// <summary>Asserts the status code, showing the body (problem details) when it is not the expected one.</summary>
    public static async Task ExpectStatusAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Fail($"{what}: expected {(int)expected} {expected}, got {(int)response.StatusCode} {response.StatusCode}. Body: {body}");
        }
    }

    /// <summary>Retries <paramref name="probe"/> until it returns a value or the timeout elapses.</summary>
    public static async Task<T> EventuallyAsync<T>(Func<Task<T?>> probe, TimeSpan timeout, string description)
        where T : class
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var value = await probe();
            if (value is not null)
            {
                return value;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0}s waiting for: {description}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
    }

    /// <summary>Asserts that <paramref name="condition"/> holds on every check during <paramref name="window"/>.</summary>
    public static async Task StaysTrueAsync(Func<Task<bool>> condition, TimeSpan window, string description)
    {
        var deadline = DateTime.UtcNow + window;
        do
        {
            Assert.True(await condition(), $"Expected to stay true for {window.TotalSeconds:0}s: {description}");
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
        while (DateTime.UtcNow < deadline);
    }
}
