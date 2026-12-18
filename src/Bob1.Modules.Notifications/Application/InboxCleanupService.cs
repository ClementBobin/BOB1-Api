namespace Bob1.Modules.Notifications.Application;

/// <summary>
/// Every 10 minutes: a notification that has an expiry date and does not recur stays in the inbox until it has been read AND
/// its date has passed; this takes it out once the date passes (reading it earlier did not). Notices removed for more than
/// 60 days are deleted for good.
/// </summary>
internal sealed class InboxCleanupService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<InboxCleanupService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Inbox cleanup failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;

        await db.UserNotifications.Where(u => u.ReadAtUtc != null && u.RemovedAtUtc == null
                && db.Notifications.Any(n => n.Id == u.NotificationId && !n.Recurring && n.ExpiresAtUtc != null && n.ExpiresAtUtc <= now))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.RemovedAtUtc, (DateTime?)now), ct);

        await db.UserNotifications.Where(u => u.RemovedAtUtc != null && u.RemovedAtUtc < now.AddDays(-60)).ExecuteDeleteAsync(ct);
    }
}
