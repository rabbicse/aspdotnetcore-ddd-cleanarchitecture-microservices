using Notification.Infrastructure.Persistence;

namespace Notification.Infrastructure.UnitTests;

/// <summary>The migrate-only run (compose's one-shot notification-migrate) is chosen by --migrate, which the host never sees.</summary>
public class MigrateOnlySwitchTests
{
    [Theory]
    [InlineData("--migrate")]
    [InlineData("--MIGRATE")]
    public void The_switch_selects_the_migrate_only_run_and_is_removed_from_the_host_arguments(string migrateSwitch)
    {
        var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(
            ["--urls=http://+:8080", migrateSwitch, "--Logging:LogLevel:Default=Warning"], out var hostArgs);

        Assert.True(migrateOnly);
        Assert.Equal(["--urls=http://+:8080", "--Logging:LogLevel:Default=Warning"], hostArgs);
    }

    [Fact]
    public void Without_the_switch_the_host_starts_with_every_argument()
    {
        string[] args = ["--urls=http://+:8080", "--Database:MigrateOnStartup=true"];

        var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(args, out var hostArgs);

        Assert.False(migrateOnly);
        Assert.Equal(args, hostArgs);
    }
}
