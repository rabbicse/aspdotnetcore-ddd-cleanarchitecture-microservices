using System.Reflection;
using KYC.Application.Abstractions.Idempotency;
using KYC.Write.Infrastructure.EventSourcing.Publishing;
using Mehedi.Application.SharedKernel.Persistence;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Persistence;

/// <summary>
/// The relational part of the write side (ADR 0006), independent of the database provider (PostgreSQL or SQL Server):
/// the idempotency index, the outbox, the inbox and the publisher's checkpoint. The customers are not here: they live in
/// their event store streams. Also the <see cref="IWriteDbContext"/> of the shared kernel.
/// </summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options), IWriteDbContext
{
    /// <summary>The stored answers to requests that carried an <c>Idempotency-Key</c> (table <c>idempotency_keys</c>).</summary>
    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    /// <summary>How far the publisher's subscription got (table <c>event_subscription_checkpoints</c>).</summary>
    public DbSet<SubscriptionCheckpoint> SubscriptionCheckpoints => Set<SubscriptionCheckpoint>();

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

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Entity configurations (EfConfigurations folder and the publisher's checkpoint).
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        // Integration events waiting to be published (Mehedi.EventBus.Outbox; staged by the publisher), and the events
        // KYC.Worker has already handled (idempotent inbox).
        modelBuilder.AddOutboxMessages();
        modelBuilder.AddInboxMessages();
    }
}
