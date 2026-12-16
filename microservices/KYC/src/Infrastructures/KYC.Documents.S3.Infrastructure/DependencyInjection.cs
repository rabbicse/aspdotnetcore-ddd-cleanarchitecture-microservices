using System.Diagnostics.CodeAnalysis;
using KYC.Application.Abstractions.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KYC.Documents.S3.Infrastructure;

[ExcludeFromCodeCoverage]
public static class DependencyInjection
{
    /// <summary>
    /// Registers <see cref="IDocumentStorage"/> on S3 / MinIO from <c>Documents:S3</c>. Without
    /// <c>Documents:S3:ServiceUrl</c> storage is off: the document endpoints answer 503 and the rest of the API works.
    /// </summary>
    /// <exception cref="OptionsValidationException">At startup, when the section is set but invalid (e.g. no secret key).</exception>
    public static IServiceCollection AddDocumentStorageInfrastructureServices(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(DocumentStorageOptions.SectionName);
        if (section.GetValue<Uri?>(nameof(DocumentStorageOptions.ServiceUrl)) is null)
        {
            services.TryAddSingleton<IDocumentStorage, UnavailableDocumentStorage>();
            return services;
        }

        services.AddOptions<DocumentStorageOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .Validate(options => !string.IsNullOrEmpty(options.SecretKey),
                $"{DocumentStorageOptions.SectionName}:SecretKey is required (an environment variable or user-secret, never appsettings).")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDocumentStorage>(provider => new S3DocumentStorage(
            provider.GetRequiredService<IOptions<DocumentStorageOptions>>().Value,
            provider.GetRequiredService<TimeProvider>()));

        return services;
    }
}
