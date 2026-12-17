using KYC.Write.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.MsSql.Infrastructure;

/// <summary>
/// SQL Server: a unique violation is error <c>2601</c> (unique index) or <c>2627</c> (unique constraint). SQL Server
/// has no separate field for the index, so it is matched in the message, where it is quoted
/// (<c>... with unique index 'UX_...'</c>).
/// </summary>
public sealed class SqlServerUniqueViolationDetector : IUniqueViolationDetector
{
    private const int DuplicateKeyInUniqueIndex = 2601;
    private const int UniqueConstraintViolation = 2627;

    public bool IsUniqueViolation(DbUpdateException exception, string indexName)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentException.ThrowIfNullOrEmpty(indexName);
        return exception.InnerException is SqlException error
               && error.Errors.Cast<SqlError>().Any(e =>
                   e.Number is DuplicateKeyInUniqueIndex or UniqueConstraintViolation
                   && e.Message.Contains($"'{indexName}'", StringComparison.Ordinal));
    }
}
