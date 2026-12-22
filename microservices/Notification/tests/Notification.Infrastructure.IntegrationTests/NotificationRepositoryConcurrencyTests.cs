using Microsoft.EntityFrameworkCore;
using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;
using Notification.Infrastructure.IntegrationTests.Fixtures;
using Notification.Infrastructure.Persistence;
using Notification.Infrastructure.Persistence.Repositories;

namespace Notification.Infrastructure.IntegrationTests;

/// <summary>
/// The notifications log's optimistic concurrency on PostgreSQL: two workers (two repositories, two connections) that
/// start an attempt on the same row; only the first commits.
/// </summary>
[Trait("Category", "Integration")]
public sealed class NotificationRepositoryConcurrencyTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private NotificationRepository Repository() =>
        new(new DbContextOptionsBuilder<NotificationDbContext>().UseNpgsql(postgres.ConnectionString).Options);

    [Fact]
    public async Task Of_two_workers_starting_an_attempt_on_a_failed_notification_only_the_first_records_it()
    {
        var key = DeduplicationKey.Create(NotificationTemplate.ToppedUp, Guid.NewGuid().ToString("D"));
        var now = DateTimeOffset.UtcNow;
        await using (var setup = Repository())
        {
            var notification = CustomerNotification.Create(key, Guid.NewGuid(), "wallet.topped-up.v1", Guid.NewGuid(), now);
            notification.TryBeginAttempt(now);
            await setup.AddAsync(notification, CancellationToken.None);
            notification.RecordFailure("SmtpCommandException: 451 try again", now);
            await setup.UpdateAsync(notification, CancellationToken.None);
        }

        await using var first = Repository();
        await using var second = Repository();
        var mine = (await first.FindAsync(key, CancellationToken.None))!;
        var theirs = (await second.FindAsync(key, CancellationToken.None))!;
        Assert.Equal(AttemptStart.Started, mine.TryBeginAttempt(now));
        Assert.Equal(AttemptStart.Started, theirs.TryBeginAttempt(now));

        await first.UpdateAsync(mine, CancellationToken.None);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => second.UpdateAsync(theirs, CancellationToken.None));

        mine.RecordSent(now);
        await first.UpdateAsync(mine, CancellationToken.None);

        // The loser's retry reads the row fresh and needs no attempt.
        var again = (await second.FindAsync(key, CancellationToken.None))!;
        Assert.Equal(NotificationStatus.Sent, again.Status);
        Assert.Equal(AttemptStart.NotNeeded, again.TryBeginAttempt(now));
        Assert.Equal(2, again.Attempts);
    }

    [Fact]
    public async Task A_second_insert_of_the_same_key_is_a_conflict()
    {
        var key = DeduplicationKey.Create(NotificationTemplate.Welcome, Guid.NewGuid().ToString("D"));
        var now = DateTimeOffset.UtcNow;
        await using var first = Repository();
        await using var second = Repository();

        await first.AddAsync(CustomerNotification.Create(key, Guid.NewGuid(), "wallet.opened.v1", Guid.NewGuid(), now), CancellationToken.None);

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            second.AddAsync(CustomerNotification.Create(key, Guid.NewGuid(), "wallet.opened.v1", Guid.NewGuid(), now), CancellationToken.None));
        Assert.NotNull(await second.FindAsync(key, CancellationToken.None));
    }
}
