using KYC.Application.Abstractions.Identity;

namespace KYC.Application.UnitTests.Support;

/// <summary>A caller for ownership tests: a customer (a user id, no operator permission) or an operator.</summary>
internal sealed class TestCaller(string? userId, bool hasFullAccess) : ICurrentCaller
{
    public static TestCaller Customer(string userId) => new(userId, hasFullAccess: false);

    public static TestCaller Operator(string userId = "operator-1") => new(userId, hasFullAccess: true);

    public string? UserId { get; } = userId;

    public bool HasFullAccess { get; } = hasFullAccess;
}
