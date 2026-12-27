using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Gateway.API.Tests;

/// <summary>What a fake service saw of one request.</summary>
public sealed record SeenRequest(string Method, string Path, string Query, IReadOnlyDictionary<string, string> Headers, string Body = "");

/// <summary>
/// A stand-in for one of the services, on Kestrel on a loopback port. It records every request and answers:
/// <c>/health/live</c> 200; <c>/ws</c> a WebSocket echo; <c>/api/created</c> 201 with an absolute <c>Location</c> on its
/// own address (like <c>CreatedAtAction</c>); <c>/api/relative</c> 201 with a relative one; anything else 200 with the
/// path, and <c>Idempotency-Replayed: true</c> when the request carried an <c>Idempotency-Key</c>, and an
/// <c>X-Read-After</c> token; <c>/api/slow?ms=</c> answers after that delay.
/// </summary>
public sealed class FakeService : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _disposed;

    private FakeService(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    public Uri Address { get; }

    public ConcurrentQueue<SeenRequest> Requests { get; } = new();

    public SeenRequest LastRequest => Requests.Last();

    /// <summary>What <c>/health/ready</c> answers: 200 when true (the default), 503 when false.</summary>
    public bool Ready { get; set; } = true;

    public static async Task<FakeService> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeService? service = null;

        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/health"))
            {
                var body = string.Empty;
                if (!context.WebSockets.IsWebSocketRequest
                    && (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")))
                {
                    using var reader = new StreamReader(context.Request.Body);
                    body = await reader.ReadToEndAsync(context.RequestAborted);
                }

                service!.Requests.Enqueue(new SeenRequest(
                    context.Request.Method,
                    context.Request.Path.Value ?? string.Empty,
                    context.Request.QueryString.Value ?? string.Empty,
                    context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                    body));
            }

            await next(context);
        });
        app.MapGet("/health/live", () => Results.Ok());
        app.MapGet("/health/ready", () => service!.Ready ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        app.MapGet("/api/slow", async (int ms, CancellationToken cancellationToken) =>
        {
            await Task.Delay(ms, cancellationToken);
            return Results.Ok(new { slept = ms });
        });
        app.Map("/ws", async context =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[4096];
            while (true)
            {
                var received = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", context.RequestAborted);
                    return;
                }

                await socket.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, context.RequestAborted);
            }
        });
        app.MapPost("/api/created", (HttpContext context) =>
            Results.Created($"{context.Request.Scheme}://{context.Request.Host}/api/things/1?v=2", new { id = 1 }));
        app.MapPost("/api/relative", () => Results.Created("/api/things/2", new { id = 2 }));
        app.Map("/{**rest}", (HttpContext context) =>
        {
            if (context.Request.Headers.ContainsKey("Idempotency-Key"))
            {
                context.Response.Headers["Idempotency-Replayed"] = "true";
            }

            // The gateway must replace this with its own correlation id.
            context.Response.Headers["X-Correlation-Id"] = "set-by-the-service";
            // A read-your-writes token, as Wallet returns after a write.
            context.Response.Headers["X-Read-After"] = "svc-token-1";
            return Results.Ok(new { path = context.Request.Path.Value });
        });

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        service = new FakeService(app, new Uri(address + "/"));
        return service;
    }

    /// <summary>A loopback address nothing listens on: a service that is not running.</summary>
    public static Uri UnusedAddress()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return new Uri($"http://127.0.0.1:{port}/");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
