using System.Net.Http.Json;
using System.Text.Json.Serialization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Notification.Infrastructure.IntegrationTests.Fixtures;

/// <summary>
/// Mailpit (https://mailpit.axllent.org): a real SMTP server that keeps what it receives and serves it over HTTP.
/// It checks the MIME Notification writes independently of the message sandbox in tools/message-sandbox. It runs with
/// <c>MP_IGNORE_DUPLICATE_IDS</c>, like a mail system that drops a second message with a <c>Message-ID</c> it has.
/// </summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    private const int SmtpPort = 1025;
    private const int HttpPort = 8025;

    private readonly IContainer _container =
        new ContainerBuilder(Environment.GetEnvironmentVariable("NOTIFICATION_TEST_MAILPIT_IMAGE") ?? "axllent/mailpit:v1.35")
            .WithPortBinding(SmtpPort, assignRandomHostPort: true)
            .WithPortBinding(HttpPort, assignRandomHostPort: true)
            .WithEnvironment("MP_IGNORE_DUPLICATE_IDS", "true")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
                request.ForPort(HttpPort).ForPath("/api/v1/info")))
            .Build();

    private Uri? _api;

    public string SmtpHost => _container.Hostname;

    public int SmtpPortOnHost => _container.GetMappedPublicPort(SmtpPort);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _api = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(HttpPort)}");
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>The messages addressed to <paramref name="to"/>, newest first, with their bodies.</summary>
    public async Task<IReadOnlyList<MailpitMessage>> MessagesToAsync(string to)
    {
        using var http = new HttpClient { BaseAddress = _api };
        var list = await http.GetFromJsonAsync<MailpitList>("/api/v1/messages?limit=500");
        var result = new List<MailpitMessage>();
        foreach (var summary in list!.Messages.Where(m => m.To.Any(a => string.Equals(a.Address, to, StringComparison.OrdinalIgnoreCase))))
        {
            result.Add((await http.GetFromJsonAsync<MailpitMessage>($"/api/v1/message/{summary.Id}"))!);
        }

        return result;
    }

    public sealed record MailpitAddress(string Name, string Address);

    public sealed record MailpitSummary([property: JsonPropertyName("ID")] string Id, IReadOnlyList<MailpitAddress> To, string Subject);

    public sealed record MailpitList(IReadOnlyList<MailpitSummary> Messages);

    public sealed record MailpitMessage(
        [property: JsonPropertyName("ID")] string Id,
        MailpitAddress From,
        IReadOnlyList<MailpitAddress> To,
        string Subject,
        string Text,
        [property: JsonPropertyName("HTML")] string Html,
        [property: JsonPropertyName("MessageID")] string MessageId);
}
