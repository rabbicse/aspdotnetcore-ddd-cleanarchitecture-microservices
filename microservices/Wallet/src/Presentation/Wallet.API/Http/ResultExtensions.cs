using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;
using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Idempotency;

namespace Wallet.API.Http;

/// <summary>Maps application <see cref="Result{T}"/> values onto HTTP responses (as in KYC).</summary>
internal static class ResultExtensions
{
    /// <summary>The response header that marks a replayed answer to a repeated <c>Idempotency-Key</c>.</summary>
    public const string ReplayedHeader = "Idempotency-Replayed";

    public static IActionResult ToActionResult<T>(
        this Result<T> result,
        ControllerBase controller,
        Func<T, IActionResult>? onSuccess = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(controller);

        if (result.Status == ResultStatus.Ok)
        {
            return onSuccess is null ? controller.Ok(result.Value) : onSuccess(result.Value);
        }

        var (statusCode, title) = result.Status switch
        {
            ResultStatus.NotFound => (StatusCodes.Status404NotFound, "Resource not found."),
            ResultStatus.Invalid => (StatusCodes.Status400BadRequest, "The request is invalid."),
            ResultStatus.Conflict => (StatusCodes.Status409Conflict, "The request conflicts with the current state."),
            ResultStatus.Unauthorized => (StatusCodes.Status401Unauthorized, "Authentication is required."),
            ResultStatus.Forbidden => (StatusCodes.Status403Forbidden, "You are not allowed to do this."),
            ResultStatus.Unavailable => (StatusCodes.Status503ServiceUnavailable, "The service is temporarily unavailable."),
            _ => (StatusCodes.Status500InternalServerError, "The request could not be completed.")
        };

        var detail = string.Join(" ", result.Errors);

        return controller.Problem(
            detail: detail.Length == 0 ? null : detail,
            statusCode: statusCode,
            title: title);
    }

    /// <summary>
    /// An idempotent command's answer: the response (first time or replayed, with <see cref="ReplayedHeader"/>), 422
    /// when the key was used for a different request, or 409 (with <c>Retry-After</c>) while an earlier request with
    /// the same key is still in flight.
    /// </summary>
    public static IActionResult ToIdempotentActionResult<T>(
        this Result<IdempotentResponse<T>> result,
        ControllerBase controller,
        Func<T, IActionResult> onSuccess)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(onSuccess);

        return result.ToActionResult(controller, response =>
        {
            switch (response.Outcome)
            {
                case IdempotentOutcome.KeyReused:
                    return controller.Problem(
                        detail: "This Idempotency-Key was already used for a different request. Use a new key.",
                        statusCode: StatusCodes.Status422UnprocessableEntity,
                        title: "The idempotency key does not match the request.");
                case IdempotentOutcome.InProgress:
                    controller.Response.Headers.RetryAfter = "1";
                    return controller.Problem(
                        detail: "A request with this Idempotency-Key is still in progress. Retry it shortly with the same key.",
                        statusCode: StatusCodes.Status409Conflict,
                        title: "The request is still in progress.");
                case IdempotentOutcome.Replayed:
                    controller.Response.Headers[ReplayedHeader] = "true";
                    break;
            }

            return onSuccess(response.Body!);
        });
    }
}
