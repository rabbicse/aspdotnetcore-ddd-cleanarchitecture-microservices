using KYC.Write.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>A migrated write-side database in a container, for one provider.</summary>
public interface IWriteStoreFixture
{
    /// <summary>A new context on the container's database, outside dependency injection.</summary>
    ApplicationDbContext CreateContext();

    /// <summary>A new context on another, unmigrated database <paramref name="database"/> in the same container.</summary>
    ApplicationDbContext CreateContext(string database);

    /// <summary>Registers the write side the way the API does for this provider.</summary>
    IServiceCollection AddWriteInfrastructure(IServiceCollection services, IConfiguration configuration);

    /// <summary>The configuration the provider's registration reads.</summary>
    IReadOnlyDictionary<string, string?> Settings { get; }
}
