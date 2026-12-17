using System.Security.Claims;
using KYC.Identity.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace KYC.API.Tests;

/// <summary>Who the request's caller is, for the ownership checks.</summary>
public sealed class HttpCurrentCallerTests
{
    private static HttpCurrentCaller CallerWith(bool authEnabled, params Claim[] claims)
    {
        var context = new DefaultHttpContext
        {
            User = claims.Length == 0 ? new ClaimsPrincipal(new ClaimsIdentity()) : new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")),
        };
        return new HttpCurrentCaller(new HttpContextAccessor { HttpContext = context }, authEnabled);
    }

    [Fact]
    public void A_token_without_operator_permissions_is_a_customer()
    {
        var caller = CallerWith(true, new Claim("sub", "user-1"), new Claim("permissions", "wallet:read"));

        Assert.Equal("user-1", caller.UserId);
        Assert.False(caller.HasFullAccess);
    }

    [Theory]
    [InlineData("kyc:read")]
    [InlineData("kyc:review")]
    public void A_token_with_an_operator_permission_has_full_access(string permission)
    {
        var caller = CallerWith(true, new Claim("sub", "op-1"), new Claim("permissions", permission));

        Assert.Equal("op-1", caller.UserId);
        Assert.True(caller.HasFullAccess);
    }

    [Fact]
    public void With_auth_off_there_is_no_user_and_full_access()
    {
        var caller = CallerWith(false, new Claim("sub", "user-1"));

        Assert.Null(caller.UserId);
        Assert.True(caller.HasFullAccess);
    }

    [Fact]
    public void An_anonymous_request_with_auth_on_has_no_user_and_no_access()
    {
        var caller = CallerWith(true);

        Assert.Null(caller.UserId);
        Assert.False(caller.HasFullAccess);
    }

    [Fact]
    public void Outside_a_request_the_caller_is_the_service_itself()
    {
        var caller = new HttpCurrentCaller(new HttpContextAccessor(), authEnabled: true);

        Assert.Null(caller.UserId);
        Assert.True(caller.HasFullAccess);
    }
}
