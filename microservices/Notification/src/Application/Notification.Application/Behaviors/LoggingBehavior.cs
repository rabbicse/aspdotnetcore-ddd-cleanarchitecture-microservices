using System.Diagnostics;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace Notification.Application.Behaviors;

/// <summary>
/// Logs the start, end and duration of every mediator request. Request contents are never logged: they may carry
/// personal data or amounts.
/// </summary>
public sealed partial class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);

        var name = typeof(TRequest).Name;
        LogHandling(logger, name);

        var started = Stopwatch.GetTimestamp();
        var response = await next().ConfigureAwait(false);

        var elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LogHandled(logger, name, elapsedMilliseconds);
        return response;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Handling {RequestName}")]
    private static partial void LogHandling(ILogger logger, string requestName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Handled {RequestName} in {ElapsedMilliseconds:0.0} ms")]
    private static partial void LogHandled(ILogger logger, string requestName, double elapsedMilliseconds);
}
