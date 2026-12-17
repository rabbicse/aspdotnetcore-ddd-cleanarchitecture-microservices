using System.Collections.Concurrent;
using Payout.Application.Abstractions.Bank;

namespace Payout.Infrastructure.UnitTests;

/// <summary>A bank whose answers the test scripts, one per call; unscripted calls are accepted.</summary>
public sealed class ScriptedBank : IBankClient
{
    private readonly ConcurrentQueue<Func<BankPayoutRequest, CancellationToken, Task<BankPayoutResponse>>> _script = new();

    public ConcurrentQueue<BankPayoutRequest> Calls { get; } = new();

    /// <summary>Completes when a call starts that hangs (see <see cref="ThenHang"/>).</summary>
    public TaskCompletionSource Hanging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ScriptedBank Then(BankPayoutResponse response)
    {
        _script.Enqueue((_, _) => Task.FromResult(response));
        return this;
    }

    public ScriptedBank ThenThrow(Exception exception)
    {
        _script.Enqueue((_, _) => Task.FromException<BankPayoutResponse>(exception));
        return this;
    }

    /// <summary>The call never answers; only the caller's timeout ends it.</summary>
    public ScriptedBank ThenHang()
    {
        _script.Enqueue(async (_, cancellationToken) =>
        {
            Hanging.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        });
        return this;
    }

    public Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken)
    {
        Calls.Enqueue(request);
        return _script.TryDequeue(out var next)
            ? next(request, cancellationToken)
            : Task.FromResult(BankPayoutResponse.Accepted("FB-" + request.IdempotencyKey.ToString("N")[..8]));
    }
}

/// <summary>A bank whose behaviour the test sets, and may change, at run time (to wrap the real FakeBank).</summary>
public sealed class DelegatingBank : IBankClient
{
    public Func<BankPayoutRequest, CancellationToken, Task<BankPayoutResponse>>? Handler { get; set; }

    public Task<BankPayoutResponse> PayAsync(BankPayoutRequest request, CancellationToken cancellationToken) =>
        (Handler ?? throw new InvalidOperationException("No bank behaviour set."))(request, cancellationToken);
}
