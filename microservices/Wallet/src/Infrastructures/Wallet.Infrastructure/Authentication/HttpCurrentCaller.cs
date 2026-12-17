using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Wallet.Application.Abstractions.Identity;

namespace Wallet.Infrastructure.Authentication;

/// <summary>
/// The caller of the current HTTP request, from its verified Chabi access token: <c>sub</c> is the user id; a
/// <c>permissions</c> claim of <c>wallet:read</c> or <c>wallet:operate</c> makes the caller an operator who may read
/// every wallet, and <c>wallet:operate</c> also lets them move money in and out of every wallet. With auth off
/// (<see cref="AuthOptions.Enabled"/> false) there is no user and every caller has full access, as before ownership
/// existed. Outside a request the caller is the service itself, like <see cref="SystemCaller"/>.
/// </summary>
public sealed class HttpCurrentCaller(IHttpContextAccessor httpContext, bool authEnabled) : ICurrentCaller
{
    private ClaimsPrincipal? User => httpContext.HttpContext?.User;

    private bool FullAccess => !authEnabled || httpContext.HttpContext is null;

    private bool Authenticated => User?.Identity?.IsAuthenticated == true;

    /// <inheritdoc />
    public string? Subject =>
        authEnabled && Authenticated && User!.FindFirst("sub")?.Value is { Length: > 0 } sub ? sub : null;

    /// <inheritdoc />
    public bool IsOperator =>
        FullAccess
        || (Authenticated && AuthenticationExtensions.Permissions.Any(permission => User!.HasClaim("permissions", permission)));

    /// <inheritdoc />
    public bool CanOperateAnyWallet =>
        FullAccess || (Authenticated && User!.HasClaim("permissions", AuthenticationExtensions.OperatePermission));
}
