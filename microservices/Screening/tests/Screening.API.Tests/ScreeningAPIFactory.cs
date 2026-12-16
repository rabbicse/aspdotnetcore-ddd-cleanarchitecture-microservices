using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Screening.API.Tests;

/// <summary>
/// Hosts Screening.API in-process in the <c>Testing</c> environment (telemetry off). Replace infrastructure with fakes
/// in <see cref="ConfigureWebHost"/> as it appears (see KYC's <c>KycApiFactory</c>).
/// </summary>
public sealed class ScreeningAPIFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
    }
}
