using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace Screening.API.Http;

/// <summary>Maps a <see cref="Result{T}"/> onto an HTTP result; failures become RFC 9457 problem details.</summary>
internal static class HttpResults
{
    public static IResult ToHttpResult<T>(this Result<T> result) => result.ToHttpResult(value => TypedResults.Ok(value));

    public static IResult ToHttpResult<T>(this Result<T> result, Func<T, IResult> onSuccess)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);

        if (result.Status == ResultStatus.Ok)
        {
            return onSuccess(result.Value);
        }

        var (statusCode, title) = result.Status switch
        {
            ResultStatus.NotFound => (StatusCodes.Status404NotFound, "Resource not found."),
            ResultStatus.Invalid => (StatusCodes.Status400BadRequest, "The request is invalid."),
            ResultStatus.Conflict => (StatusCodes.Status409Conflict, "The request conflicts with the current state."),
            ResultStatus.Forbidden => (StatusCodes.Status403Forbidden, "Forbidden."),
            ResultStatus.Unavailable => (StatusCodes.Status503ServiceUnavailable, "A dependency is unavailable."),
            _ => (StatusCodes.Status500InternalServerError, "The request could not be completed."),
        };

        var detail = string.Join(" ", result.Errors);
        return TypedResults.Problem(detail: detail.Length == 0 ? null : detail, statusCode: statusCode, title: title);
    }
}
