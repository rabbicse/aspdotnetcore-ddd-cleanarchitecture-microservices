using System.Diagnostics;
using FluentValidation;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;
using Wallet.Domain.SeedWork;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Wallet.API.Http;

/// <summary>
/// Turns unhandled exceptions into RFC 9457 problem-details responses, as in KYC: FluentValidation failures become
/// HTTP 400 with per-field errors, a <see cref="ConcurrencyConflictException"/> 409, a <see cref="ShardFrozenException"/> (the wallet's
/// virtual shard is being moved, S3) 503 with <c>Retry-After</c>, a <see cref="DomainException"/> that a use case did not handle becomes 422, and
/// everything else becomes HTTP 500 without leaking exception details.
/// </summary>
internal sealed partial class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IHostEnvironment environment) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // The client went away; there is nobody to answer and nothing worth logging as an error.
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            httpContext.Response.StatusCode = 499;
            return true;
        }

        ProblemDetails problem;

        if (exception is ValidationException validationException)
        {
            var errors = validationException.Errors
                .GroupBy(failure => failure.PropertyName)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray());

            problem = new ValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred."
            };
        }
        else if (exception is ConcurrencyConflictException)
        {
            // The use cases answer 409 themselves; this is the safety net for one that does not.
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "The request conflicts with the current state.",
                Detail = "Another request changed the same data first. Retry the request."
            };
        }
        else if (exception is ShardFrozenException)
        {
            // A move freezes a virtual shard for seconds: nothing was saved, the same request succeeds shortly.
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "The wallet is being moved to another database.",
                Detail = "Nothing was changed. Retry the request in a moment.",
            };
            httpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(ShardFrozenException.RetryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (exception is DomainException domainException)
        {
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "The request breaks a business rule.",
                Detail = domainException.Message
            };
        }
        else
        {
            LogUnhandled(logger, exception, httpContext.Request.Method, httpContext.Request.Path);

            problem = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred."
            };

            // Developers and the in-process tests need the cause; production callers must never see it.
            if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
            {
                problem.Detail = exception.ToString();
            }
        }

        problem.Instance = httpContext.Request.Path;
        problem.Extensions["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = problem.Status!.Value;
        await httpContext.Response.WriteAsJsonAsync(
            problem, problem.GetType(), options: null, contentType: "application/problem+json", cancellationToken).ConfigureAwait(false);

        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception while processing {Method} {Path}")]
    private static partial void LogUnhandled(ILogger logger, Exception exception, string method, PathString path);
}
