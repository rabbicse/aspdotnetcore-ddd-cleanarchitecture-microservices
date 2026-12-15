using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;

namespace KYC.Application.Abstractions.Jobs;

/// <summary>Turns a use case's <see cref="Result{T}"/> into a job outcome.</summary>
public static class ResultJobExtensions
{
    /// <summary>
    /// Success becomes <see cref="JobResult.Succeeded"/> with the value <paramref name="toJobValue"/> makes.
    /// Failures the caller caused (invalid input, not found, a conflict, access refused) are permanent: running the
    /// same input again gives the same answer. Everything else (a failed save, an unavailable dependency) is retried.
    /// </summary>
    public static JobResult ToJobResult<T>(this Result<T> result, Func<T, object?> toJobValue)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(toJobValue);

        if (result.Status == ResultStatus.Ok)
        {
            return JobResult.Succeeded(toJobValue(result.Value));
        }

        var error = string.Join(" ", result.Errors);
        if (error.Length == 0)
        {
            error = $"The use case returned {result.Status}.";
        }

        return result.Status switch
        {
            ResultStatus.Invalid or ResultStatus.NotFound or ResultStatus.Conflict
                or ResultStatus.Unauthorized or ResultStatus.Forbidden => JobResult.Permanent(error),
            _ => JobResult.Retry(error)
        };
    }
}
