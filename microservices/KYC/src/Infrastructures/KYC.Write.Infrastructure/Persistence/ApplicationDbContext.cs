using System.Reflection;
using KYC.Application.Abstractions.Idempotency;
using KYC.Domain.Aggregates.CustomerAggregate;
using Mehedi.Application.SharedKernel.Persistence;
using KYC.Domain.SeedWork;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// The write model's EF Core context, independent of the database provider (PostgreSQL or SQL Server). Also the <see cref="IWriteDbContext"/> used by the
/// shared <c>CommandRepository</c> and <c>UnitOfWork</c>.
/// </summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options), IWriteDbContext
{
    private readonly List<Func<CancellationToken, Task>> _afterCommit = [];

    /// <summary>The customers.</summary>
    public DbSet<Customer> Customers => Set<Customer>();

    /// <summary>The stored answers to requests that carried an <c>Idempotency-Key</c> (table <c>idempotency_keys</c>).</summary>
    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    /// <summary>
    /// Defers <paramref name="work"/> until the current transaction commits (run by the after-commit interceptor that
    /// <c>AddWriteStore</c> registers); a rollback discards it. For work that must not happen unless the data is
    /// durable, when the transaction belongs to someone else (the inbox filter).
    /// </summary>
    public void AfterCommit(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        _afterCommit.Add(work);
    }

    internal async Task RunAfterCommitAsync(CancellationToken cancellationToken)
    {
        // Taken before running: the work may itself save (and commit) through this context.
        var pending = _afterCommit.ToList();
        _afterCommit.Clear();
        foreach (var work in pending)
        {
            await work(cancellationToken).ConfigureAwait(false);
        }
    }

    internal void DiscardAfterCommit() => _afterCommit.Clear();

    /// <inheritdoc />
    public IQueryable<TEntity> Entities<TEntity>() where TEntity : class => Set<TEntity>();

    /// <inheritdoc />
    /// <remarks>Use <c>{0}</c>, <c>{1}</c>... placeholders for <paramref name="parameters"/>; they are sent as SQL parameters.</remarks>
    public async Task<IEnumerable<TEntity>> FromSqlRawAsync<TEntity>(string sql, params object[] parameters)
        where TEntity : class =>
        await Set<TEntity>().FromSqlRaw(sql, parameters).AsNoTracking().ToListAsync();

    /// <inheritdoc />
    /// <remarks><typeparamref name="TResponse"/> does not have to be an entity: its properties are matched to the result columns.</remarks>
    public async Task<IEnumerable<TResponse>> FromSqlRawAsync<TEntity, TResponse>(string sql, params object[] parameters)
        where TEntity : class
        where TResponse : class =>
        await Database.SqlQueryRaw<TResponse>(sql, parameters).ToListAsync();

    /// <inheritdoc />
    /// <remarks>
    /// Runs <c>SELECT * FROM functionName(@p0, @p1, ...)</c> with the public properties of <paramref name="parameters"/>
    /// as SQL parameters, in declaration order. <paramref name="functionName"/> is inserted as-is, so never pass user input.
    /// </remarks>
    public async Task<IEnumerable<T>> FromSqlFunctionAsync<T>(string functionName, object parameters) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        ArgumentNullException.ThrowIfNull(parameters);

        var values = parameters.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.GetValue(parameters))
            .ToArray();
        var placeholders = string.Join(", ", values.Select((_, index) => $"{{{index}}}"));

        return await Database.SqlQueryRaw<T>($"SELECT * FROM {functionName}({placeholders})", values!).ToListAsync();
    }

    /// <summary>
    /// The filter of the unique owner index (<see cref="EfConfigurations.CustomerConfiguration.OwnerIndexName"/>) for
    /// the database provider <paramref name="providerName"/>: rows with an owner that are not deleted.
    /// </summary>
    public static string LiveOwnerFilter(string? providerName) => providerName switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => "[OwnerId] IS NOT NULL AND [IsDeleted] = 0",
        "Npgsql.EntityFrameworkCore.PostgreSQL" => "\"OwnerId\" IS NOT NULL AND NOT \"IsDeleted\"",

        // SQLite (tests) and other databases that store booleans as integers.
        _ => "\"OwnerId\" IS NOT NULL AND \"IsDeleted\" = 0",
    };

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Entity configurations (EfConfigurations folder).
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        // One customer per user: the owner index only covers customers that have an owner and are not deleted. The
        // filter is SQL, so it is written per provider (each provider's migrations carry its own).
        modelBuilder.Entity<Customer>()
            .HasIndex(customer => customer.OwnerId)
            .HasFilter(LiveOwnerFilter(Database.ProviderName));

        // Domain events live on the aggregates in memory only.
        modelBuilder.Ignore<DomainEvent>();

        // Integration events waiting to be published (transactional outbox, Mehedi.EventBus.Outbox), and the events
        // KYC.Worker has already projected (idempotent inbox).
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
