using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KYC.Write.Postgres.Infrastructure;

/// <summary>PostgreSQL: a unique violation is SQLSTATE <c>23505</c>, and the error names the index (constraint).</summary>
public sealed class PostgresUniqueViolationDetector : IUniqueViolationDetector
{
    public bool IsUniqueViolation(DbUpdateException exception, string indexName)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } error
               && string.Equals(error.ConstraintName, indexName, StringComparison.Ordinal);
    }
}
