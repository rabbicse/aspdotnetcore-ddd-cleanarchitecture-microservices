namespace KYC.Write.Infrastructure;

/// <summary>The relational databases the write side runs on, chosen with the <c>Database:Provider</c> setting.</summary>
public enum WriteDatabaseProvider
{
    /// <summary>PostgreSQL (the default), normally reached through PgBouncer.</summary>
    Postgres,

    /// <summary>Microsoft SQL Server.</summary>
    SqlServer,
}
