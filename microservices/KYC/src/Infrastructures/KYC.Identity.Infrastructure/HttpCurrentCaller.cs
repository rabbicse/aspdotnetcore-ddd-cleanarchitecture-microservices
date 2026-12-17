using System.Security.Claims;
using KYC.Application.Abstractions.Identity;
using Microsoft.AspNetCore.Http;

namespace KYC.Identity.Infrastructure;

/// <summary>
/// The caller of the current HTTP request, from its verified Chabi access token: <c>sub</c> is the user id, and a
/// <c>permissions</c> claim of <c>kyc:read</c> or <c>kyc:review</c> makes the caller an operator with full access.
/// With auth off (<see cref="AuthOptions.Enabled"/> false) there is no user and every caller has full access, as before
/// ownership existed. Outside a request (the API's background job workers) the caller is the service itself, like
/// <see cref="SystemCaller"/>.
/// </summary>
public sealed class HttpCurrentCaller(IHttpContextAccessor httpContext, bool authEnabled) : ICurrentCaller
{
    private ClaimsPrincipal? User => httpContext.HttpContext?.User;

    /// <inheritdoc />
    public string? UserId =>
        authEnabled && User?.Identity?.IsAuthenticated == true && User.FindFirst("sub")?.Value is { Length: > 0 } sub
            ? sub
            : null;

    /// <inheritdoc />
    public bool HasFullAccess =>
        !authEnabled
        || httpContext.HttpContext is null
        || (User?.Identity?.IsAuthenticated == true
            && AuthenticationExtensions.Permissions.Any(permission => User.HasClaim("permissions", permission)));
}
