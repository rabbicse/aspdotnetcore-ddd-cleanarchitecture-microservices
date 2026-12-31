using KYC.Application.UseCases.Customers.DTOs;
using KYC.Cache.Infrastructure;
using Mehedi.Application.SharedKernel.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.UnitTests.Cache;

/// <summary>A cache hit must return the same customer as a miss: nothing may be lost in serialization.</summary>
public class CacheRoundTripTests
{
    [Fact]
    public async Task A_rejected_customer_keeps_every_field_when_read_back_from_the_cache()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:CacheConnection"] = "unused:6379",
                ["CacheOptions:ExpirationInSeconds"] = "60",
            })
            .Build();
        var services = new ServiceCollection().AddLogging().AddCacheCore(configuration);
        // Registered last, so it replaces the server-backed cache.
        services.AddSingleton<IDistributedCache>(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();

        var rejected = new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", new DateTime(1990, 12, 10))
        {
            OwnerId = "user-1",
            Documents = [new(Guid.NewGuid(), "Selfie", "image/png", 3, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))],
        }.WithStatus("Rejected", "blurry photo");

        await cache.GetOrCreateAsync("customer", () => Task.FromResult(rejected));
        var cached = await cache.GetOrCreateAsync("customer",
            () => Task.FromException<CustomerQueryModel>(new InvalidOperationException("expected a cache hit")));

        Assert.Equal("blurry photo", cached.RejectionReason);
        Assert.Equal(rejected.Status, cached.Status);
        Assert.Equal(rejected.FullName, cached.FullName);
        Assert.Equal(rejected.Dob, cached.Dob);
        Assert.Equal(rejected.OwnerId, cached.OwnerId);
        Assert.Equal(rejected.Documents, cached.Documents);
    }
}
