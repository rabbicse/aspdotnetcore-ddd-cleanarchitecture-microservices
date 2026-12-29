using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.Sharding.Resharding;

/// <summary>
/// The tables a move takes along: every table of the model with a <c>vshard</c> column (the inbox's included), read
/// from the EF model so a new table is never forgotten. <see cref="Names"/> is in delete order (rows that point at
/// others first), which a cleanup or a rollback needs with the foreign keys in place.
/// </summary>
public sealed class ReshardTables
{
    private ReshardTables(IReadOnlyList<string> names) => Names = names;

    /// <summary>The table names, children before the tables they reference.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The inbox: copied, but not compared row by row (the library's retention may delete its old rows).</summary>
    public const string Inbox = "inbox_messages";

    public static ReshardTables From(IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        using var scope = scopes.CreateScope();
        return From(scope.ServiceProvider.GetRequiredService<WalletDbContext>().Model);
    }

    public static ReshardTables From(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var types = model.GetEntityTypes()
            .Where(type => type.FindProperty(VirtualShardColumn.Property) is not null && type.GetTableName() is not null)
            .ToList();
        var remaining = types.ToDictionary(type => type.GetTableName()!, StringComparer.Ordinal);
        var ordered = new List<string>();
        while (remaining.Count > 0)
        {
            // A table nothing left references can go first.
            var next = remaining.Keys
                .Where(table => !remaining.Values.Any(other => other.GetTableName() != table
                    && other.GetForeignKeys().Any(key => key.PrincipalEntityType.GetTableName() == table)))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault()
                ?? remaining.Keys.Order(StringComparer.Ordinal).First(); // a cycle: none in Wallet's model
            ordered.Add(next);
            remaining.Remove(next);
        }

        return new ReshardTables(ordered);
    }
}
