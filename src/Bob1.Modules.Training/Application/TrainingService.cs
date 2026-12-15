using Bob1.Shared.Contracts.Club;
using Bob1.Shared.Contracts.Identity;
using Bob1.Shared.Contracts.Notifications;

namespace Bob1.Modules.Training.Application;

internal sealed record SeriesRequest(Guid TeamId, string Title, Guid? VenueId, string? Location, DateOnly FirstDate, DateOnly LastDate,
    string[] Days, TimeOnly StartTime, int DurationMinutes, int? Capacity, string? Notes);

internal sealed record SessionUpdateRequest(DateTime StartsAtUtc, DateTime EndsAtUtc, Guid? VenueId, string? Location, int? Capacity, string? Notes);

internal sealed record SeriesCreated(Guid SeriesId, int Sessions);

internal sealed class TrainingService(
    TrainingDbContext db, IClubApi club, IIdentityApi identity, INotificationsApi notifications,
    ICurrentUser user, TimeProvider clock, ILogger<TrainingService> log)
{
    private const int MaxSessionsPerSeries = 150;

    // ---- Coach side -------------------------------------------------------------------------------------------

    public async Task<Result> EnsureCoachAsync(Guid teamId, CancellationToken ct)
    {
        if (user.IsInRole(Policies.Admin)) return Result.Success();
        var team = await club.GetTeamAsync(teamId, ct);
        if (team is null) return TrainingErrors.TeamNotFound;
        return team.CoachUserId == user.UserId && user.IsInRole(Policies.Staff) ? Result.Success() : TrainingErrors.NotCoach;
    }

    public async Task<Result<SeriesCreated>> CreateSeriesAsync(SeriesRequest r, CancellationToken ct)
    {
        var team = await club.GetTeamAsync(r.TeamId, ct);
        if (team is null) return TrainingErrors.TeamNotFound;
        if (await EnsureCoachAsync(r.TeamId, ct) is { IsSuccess: false } denied) return denied.Error;

        if (!WeekdaysExtensions.TryParse(r.Days, out var days))
            return Error.Validation("days.invalid", "Days must be a non-empty list of weekday names (Monday...Sunday).");
        if (Guard.First(Guard.NotBlank(r.Title, "title", 100), Guard.InRange(r.DurationMinutes, "durationMinutes", 15, 300),
                r.Capacity is { } c ? Guard.InRange(c, "capacity", 1, 100) : null) is { } invalid) return invalid;
        if (r.LastDate < r.FirstDate) return Error.Validation("period.invalid", "The period must end on or after its first day.");

        var now = clock.GetUtcNow().UtcDateTime;
        var venueName = r.VenueId is { } v ? (await club.GetVenueAsync(v, ct))?.Name : null;
        if (r.VenueId is not null && venueName is null) return Error.NotFound("venue.not_found", "Venue not found.");
        // Location: what the coach typed, else the venue picked, else the team's usual training venue.
        var location = !string.IsNullOrWhiteSpace(r.Location) ? r.Location.Trim() : venueName ?? team.TrainingVenueName;
        if (location is null) return Error.Validation("location.required", "A location (or a venue) is required.");
        if (location.Length > 200) return Error.Validation("location.too_long", "'location' must be at most 200 characters.");
        var venueId = r.VenueId ?? (string.IsNullOrWhiteSpace(r.Location) ? team.TrainingVenueId : null);

        var series = TrainingSeries.Create(team.Id, r.Title.Trim(), venueId, location, r.FirstDate, r.LastDate, days, r.StartTime,
            r.DurationMinutes, r.Capacity, r.Notes?.Trim(), user.UserId, now);
        var sessions = series.GenerateSessions().Where(s => s.StartsAtUtc > now).ToList();
        if (sessions.Count == 0) return Error.Validation("period.empty", "No training falls in this period (all dates are past or on other weekdays).");
        if (sessions.Count > MaxSessionsPerSeries)
            return Error.Validation("period.too_long", $"A series is limited to {MaxSessionsPerSeries} sessions; split the period.");

        db.Series.Add(series);
        db.Sessions.AddRange(sessions);
        await db.SaveChangesAsync(ct);

        await Safe.RunAsync(log, "training series created", async () =>
        {
            var audience = await identity.GetUserIdsByTeamsAsync([team.Id], ct);
            await notifications.SendToUsersAsync(audience, "Nouveaux entraînements",
                $"{team.Name} : {series.Title} ({location}), {sessions.Count} séance(s), première le {Dates.Label(sessions[0].StartsAtUtc)}.",
                Data("training_created", sessions[0], series.Id), ct, adminVisible: false);
        });
        return new SeriesCreated(series.Id, sessions.Count);
    }

    public async Task<Result> UpdateSessionAsync(Guid sessionId, SessionUpdateRequest r, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Registrations).SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) return TrainingErrors.SessionNotFound;
        if (await EnsureCoachAsync(session.TeamId, ct) is { IsSuccess: false } denied) return denied.Error;

        var starts = Dates.ToUtc(r.StartsAtUtc);
        var ends = Dates.ToUtc(r.EndsAtUtc);
        if (ends <= starts) return Error.Validation("period.invalid", "The session must end after it starts.");
        var venueName = r.VenueId is { } v ? (await club.GetVenueAsync(v, ct))?.Name : null;
        if (r.VenueId is not null && venueName is null) return Error.NotFound("venue.not_found", "Venue not found.");
        var location = !string.IsNullOrWhiteSpace(r.Location) ? r.Location.Trim() : venueName ?? session.Location;
        if (r.Capacity is { } cap && Guard.InRange(cap, "capacity", 1, 100) is { } badCap) return badCap;

        var (oldStart, oldLocation) = (session.StartsAtUtc, session.Location);
        var updated = session.Update(starts, ends, r.VenueId ?? session.VenueId, location, r.Capacity, r.Notes?.Trim());
        if (!updated.IsSuccess) return updated;
        if (!await SaveAsync(ct)) return TrainingErrors.Contention;

        if (oldStart != session.StartsAtUtc || oldLocation != session.Location)
            await Safe.RunAsync(log, "training updated", async () =>
            {
                var changes = new List<string>();
                if (oldStart != session.StartsAtUtc) changes.Add($"nouvel horaire {Dates.Label(session.StartsAtUtc)}");
                if (oldLocation != session.Location) changes.Add($"lieu : {session.Location}");
                var team = await club.GetTeamAsync(session.TeamId, ct);
                await notifications.SendToUsersAsync(await TeamAndPlayersAsync(session, ct), "Entraînement modifié",
                    $"{team?.Name} : {session.Title}, {string.Join(", ", changes)}.", Data("training_updated", session), ct, adminVisible: false);
            });
        return Result.Success();
    }

    public async Task<Result> CancelSessionAsync(Guid sessionId, string? reason, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Registrations).SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) return TrainingErrors.SessionNotFound;
        if (await EnsureCoachAsync(session.TeamId, ct) is { IsSuccess: false } denied) return denied.Error;

        var cancelled = session.Cancel(reason?.Trim());
        if (!cancelled.IsSuccess) return cancelled;
        await db.SaveChangesAsync(ct);
        await NotifyCancelledAsync([session], reason, ct);
        return Result.Success();
    }

    /// <summary>Stops a recurrence: every future session of the series is cancelled (past ones stay as history).</summary>
    public async Task<Result<int>> CancelSeriesAsync(Guid seriesId, string? reason, CancellationToken ct)
    {
        var series = await db.Series.SingleOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null) return TrainingErrors.SeriesNotFound;
        if (await EnsureCoachAsync(series.TeamId, ct) is { IsSuccess: false } denied) return denied.Error;

        var now = clock.GetUtcNow().UtcDateTime;
        var future = await db.Sessions.Include(s => s.Registrations)
            .Where(s => s.SeriesId == seriesId && s.StartsAtUtc > now && s.Status == SessionStatus.Scheduled).ToListAsync(ct);
        foreach (var s in future) s.Cancel(reason?.Trim());
        series.MarkCancelled();
        await db.SaveChangesAsync(ct);
        if (future.Count > 0) await NotifyCancelledAsync(future, reason, ct);
        return future.Count;
    }

    public async Task<Result> DecideAsync(Guid registrationId, bool confirm, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Registrations)
            .SingleOrDefaultAsync(s => s.Registrations.Any(r => r.Id == registrationId), ct);
        if (session is null) return TrainingErrors.RegistrationNotFound;
        if (await EnsureCoachAsync(session.TeamId, ct) is { IsSuccess: false } denied) return denied.Error;

        var now = clock.GetUtcNow().UtcDateTime;
        var playerId = session.Registrations.Single(r => r.Id == registrationId).UserId;
        var result = confirm ? session.Confirm(registrationId, user.UserId, now) : session.Decline(registrationId, user.UserId, now);
        if (!result.IsSuccess) return result;
        if (!await SaveAsync(ct)) return TrainingErrors.Contention;

        await Safe.RunAsync(log, "training decision", async () =>
        {
            var team = await club.GetTeamAsync(session.TeamId, ct);
            var when = Dates.Label(session.StartsAtUtc);
            await notifications.SendToUsersAsync(await PlayerAndFamilyAsync(playerId, ct),
                confirm ? "Inscription confirmée" : "Inscription refusée",
                confirm ? $"{team?.Name} : le coach a confirmé ta place à {session.Title}, {when} ({session.Location})."
                        : $"{team?.Name} : le coach n'a pas retenu ta demande pour {session.Title}, {when}.",
                Data(confirm ? "training_confirmed" : "training_declined", session), ct, adminVisible: false);
        });
        return Result.Success();
    }

    // ---- Player side ------------------------------------------------------------------------------------------

    public async Task<Result> RegisterAsync(Guid sessionId, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Registrations).SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) return TrainingErrors.SessionNotFound;
        if (!await identity.IsInTeamsAsync(user.UserId, null, [session.TeamId], ct)) return TrainingErrors.NotInTeam;

        var registered = session.Register(user.UserId, clock.GetUtcNow().UtcDateTime);
        if (!registered.IsSuccess) return registered;
        if (!await SaveAsync(ct)) return TrainingErrors.Contention;

        await Safe.RunAsync(log, "training registration requested", async () =>
        {
            var team = await club.GetTeamAsync(session.TeamId, ct);
            var name = (await identity.GetUserNamesAsync([user.UserId], ct)).GetValueOrDefault(user.UserId, "Un joueur");
            var data = Data("training_registration_requested", session);
            var body = $"{name} souhaite participer à {session.Title}, {Dates.Label(session.StartsAtUtc)}.";
            if (team?.CoachUserId is { } coach)
                await notifications.SendToPersonAsync(coach, "Demande d'inscription", body, data, ct);
            else
                await notifications.NotifyAdminsAsync("Demande d'inscription (équipe sans coach)", $"{team?.Name} : {body}", data, user.UserId, ct);
            await notifications.SendToPersonAsync(user.UserId, "Demande envoyée",
                $"Le coach doit confirmer ta place à {session.Title}, {Dates.Label(session.StartsAtUtc)}.", data, ct, push: false);
        });
        return Result.Success();
    }

    public async Task<Result> WithdrawAsync(Guid sessionId, CancellationToken ct)
    {
        var session = await db.Sessions.Include(s => s.Registrations).SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) return TrainingErrors.SessionNotFound;

        var wasConfirmed = session.Registrations.Any(r => r.UserId == user.UserId && r.Status == RegistrationStatus.Confirmed);
        var withdrawn = session.Withdraw(user.UserId, clock.GetUtcNow().UtcDateTime);
        if (!withdrawn.IsSuccess) return withdrawn;
        if (!await SaveAsync(ct)) return TrainingErrors.Contention;

        if (wasConfirmed)   // the coach counted on this player
            await Safe.RunAsync(log, "training withdrawal", async () =>
            {
                var team = await club.GetTeamAsync(session.TeamId, ct);
                var name = (await identity.GetUserNamesAsync([user.UserId], ct)).GetValueOrDefault(user.UserId, "Un joueur");
                if (team?.CoachUserId is { } coach)
                    await notifications.SendToPersonAsync(coach, "Désistement",
                        $"{name} ne viendra plus à {session.Title}, {Dates.Label(session.StartsAtUtc)}.", Data("training_withdrawn", session), ct);
            });
        return Result.Success();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException)   // includes the concurrency exception: someone else changed the session (capacity race)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private async Task NotifyCancelledAsync(IReadOnlyList<TrainingSession> sessions, string? reason, CancellationToken ct) =>
        await Safe.RunAsync(log, "training cancelled", async () =>
        {
            var team = await club.GetTeamAsync(sessions[0].TeamId, ct);
            var why = string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim()})";
            var body = sessions.Count == 1
                ? $"{team?.Name} : {sessions[0].Title} du {Dates.Label(sessions[0].StartsAtUtc)} est annulé{why}."
                : $"{team?.Name} : {sessions.Count} séances de {sessions[0].Title} sont annulées à partir du {Dates.Label(sessions[0].StartsAtUtc)}{why}.";
            await notifications.SendToUsersAsync(await TeamAndPlayersAsync(sessions[0], ct), "Entraînement annulé", body,
                Data("training_cancelled", sessions[0], sessions[0].SeriesId), ct, adminVisible: false);
        });

    /// <summary>Everyone the team reaches (players + their families), the registered ones included.</summary>
    private async Task<IReadOnlyList<Guid>> TeamAndPlayersAsync(TrainingSession s, CancellationToken ct) =>
        (await identity.GetUserIdsByTeamsAsync([s.TeamId], ct)).Concat(s.Registrations.Select(r => r.UserId)).Distinct().ToList();

    private async Task<IReadOnlyList<Guid>> PlayerAndFamilyAsync(Guid playerId, CancellationToken ct)
    {
        var ids = new List<Guid> { playerId };
        if ((await identity.GetMemberAsync(playerId, ct))?.FamilyId is { } family)
            ids.AddRange(await identity.GetUserIdsOfFamilyAsync(family, ct));
        return ids.Distinct().ToList();
    }

    internal static Dictionary<string, string> Data(string type, TrainingSession s, Guid? seriesId = null)
    {
        var d = new Dictionary<string, string> { ["type"] = type, ["teamId"] = s.TeamId.ToString(), ["sessionId"] = s.Id.ToString() };
        if (seriesId is { } id) d["seriesId"] = id.ToString();
        return d;
    }
}
