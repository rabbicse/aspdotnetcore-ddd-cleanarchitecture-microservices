using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// Tells whether a failed save broke a given unique index. The error codes are the database provider's, so each
/// provider project registers its own (PostgreSQL: SQLSTATE <c>23505</c> with the constraint name; SQL Server: error
/// <c>2601</c>/<c>2627</c> naming the index); without one, no failure is recognised and it surfaces as it is.
/// </summary>
public interface IUniqueViolationDetector
{
    /// <summary>Whether <paramref name="exception"/> is a unique violation of the index named <paramref name="indexName"/>.</summary>
    bool IsUniqueViolation(DbUpdateException exception, string indexName);
}

/// <summary>The default when no provider registered a detector: recognises nothing.</summary>
internal sealed class NoUniqueViolationDetector : IUniqueViolationDetector
{
    public bool IsUniqueViolation(DbUpdateException exception, string indexName) => false;
}
