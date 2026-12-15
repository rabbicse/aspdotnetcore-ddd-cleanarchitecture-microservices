using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KYC.BackgroundJobs.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> build the context without starting the API:
/// <c>dotnet ef migrations add &lt;Name&gt; --project src/Infrastructures/KYC.BackgroundJobs.Infrastructure</c>.
/// The connection string is only used by commands that talk to a database (<c>database update</c>); set
/// <c>KYC_JOBS_CONNECTION</c> for those.
/// </summary>
internal sealed class JobsDbContextFactory : IDesignTimeDbContextFactory<JobsDbContext>
{
    public JobsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("KYC_JOBS_CONNECTION")
            ?? "Host=localhost;Port=5432;Database=kyc_jobs;Username=postgres;Password=CHANGE_ME";

        var options = new DbContextOptionsBuilder<JobsDbContext>();
        DependencyInjection.ConfigureNpgsql(options, connectionString);
        return new JobsDbContext(options.Options);
    }
}
