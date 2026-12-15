using Bob1.Shared.Contracts.Club;
using Bob1.Shared.Contracts.Identity;
using Bob1.Shared.Contracts.Notifications;

namespace Bob1.Modules.Training.Application;

/// <summary>
/// Every 15 minutes, three reminders (each de-duplicated by a key through <see cref="INotificationsApi.SendToUsersOnceAsync"/>):
/// confirmed players the day before, team players who did not answer 2 days before, and the coach when requests wait.
/// </summary>
internal sealed class TrainingReminderService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TrainingReminderService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Training reminder run failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TrainingDbContext>();
        var club = scope.ServiceProvider.GetRequiredService<IClubApi>();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityApi>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationsApi>();

        var now = clock.GetUtcNow().UtcDateTime;
        var sessions = await db.Sessions.AsNoTracking().Include(s => s.Registrations)
            .Where(s => s.Status == SessionStatus.Scheduled && s.StartsAtUtc > now && s.StartsAtUtc <= now.AddHours(48)).ToListAsync(ct);

        foreach (var s in sessions)
        {
            var when = Dates.Label(s.StartsAtUtc);
            var team = await club.GetTeamAsync(s.TeamId, ct);

            if (s.StartsAtUtc <= now.AddHours(24))
            {
                var confirmed = s.Registrations.Where(r => r.Status == RegistrationStatus.Confirmed).Select(r => r.UserId).ToList();
                await notifications.SendToUsersOnceAsync($"training-j1:{s.Id}", confirmed, "Entraînement demain",
                    $"{team?.Name} : {s.Title}, {when} ({s.Location}).", TrainingService.Data("training_reminder", s), ct);
            }

            var answered = s.Registrations.Where(r => r.Status != RegistrationStatus.Cancelled).Select(r => r.UserId).ToHashSet();
            var silent = (await identity.GetPlayerIdsByTeamsAsync([s.TeamId], ct)).Where(p => !answered.Contains(p)).ToList();
            await notifications.SendToUsersOnceAsync($"training-open:{s.Id}", silent, "Entraînement à venir",
                $"{team?.Name} : {s.Title}, {when} ({s.Location}). Inscris-toi pour que le coach confirme ta place.",
                TrainingService.Data("training_open", s), ct);

            var pending = s.Registrations.Count(r => r.Status == RegistrationStatus.Pending);
            if (pending > 0 && team?.CoachUserId is { } coach)
                await notifications.SendToUsersOnceAsync($"training-pending:{s.Id}:{now:yyyyMMdd}", [coach], "Demandes en attente",
                    $"{pending} demande(s) à confirmer pour {s.Title}, {when}.", TrainingService.Data("training_pending", s), ct);
        }
    }
}
