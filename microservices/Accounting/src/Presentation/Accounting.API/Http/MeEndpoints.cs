using System.Security.Claims;

namespace Accounting.API.Http;

/// <summary>
/// <c>GET /api/me</c>: the caller as the access token describes it (Chabi's <c>sub</c>, <c>client_id</c>, <c>tid</c>,
/// <c>roles</c>, <c>permissions</c>). A quick way to check a token against this service; see docs/identity.md.
/// </summary>
internal static class MeEndpoints
{
    public static IEndpointRouteBuilder MapMe(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/api/me", (ClaimsPrincipal user) => TypedResults.Ok(Me.From(user)))
            .WithName("GetMe")
            .WithSummary("The authenticated caller's identity, roles and permissions.");
        return endpoints;
    }

    internal sealed record Me(
        bool Authenticated,
        string? Subject,
        string? ClientId,
        string? TenantId,
        IReadOnlyList<string> Roles,
        IReadOnlyList<string> Permissions)
    {
        public static Me From(ClaimsPrincipal user) => new(
            user.Identity?.IsAuthenticated == true,
            user.FindFirst("sub")?.Value,
            user.FindFirst("client_id")?.Value,
            user.FindFirst("tid")?.Value,
            [.. user.FindAll("roles").Select(claim => claim.Value)],
            [.. user.FindAll("permissions").Select(claim => claim.Value)]);
    }
}
