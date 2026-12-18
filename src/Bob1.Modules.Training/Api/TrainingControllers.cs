using Bob1.Shared.Contracts.Club;
using Bob1.Shared.Contracts.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bob1.Modules.Training.Api;

internal sealed record TrainingQuery(Guid? TeamId, DateTime? From, DateTime? To, bool? IncludeCancelled, int? Skip, int? Take);

internal sealed record TrainingDto(
    Guid Id, Guid? SeriesId, Guid TeamId, string? TeamName, string Title, DateTime StartsAtUtc, DateTime EndsAtUtc,
    Guid? VenueId, string Location, int? Capacity, int ConfirmedCount, int PendingCount, string? Notes, string Status, string? CancelReason,
    string? MyStatus, Guid? MyRegistrationId);

internal sealed record RegistrationDto(Guid Id, Guid UserId, string PlayerName, string Status, DateTime RequestedAtUtc, DateTime? DecidedAtUtc);
internal sealed record CancelRequest(string? Reason);
internal sealed record PendingDto(Guid RegistrationId, Guid SessionId, Guid TeamId, string? TeamName, string Title, DateTime StartsAtUtc,
    Guid UserId, string PlayerName, DateTime RequestedAtUtc);

internal static class TrainingMapping
{
    public static TrainingDto ToDto(this TrainingSession s, string? teamName, Guid? me)
    {
        var mine = me is null ? null : s.Registrations.SingleOrDefault(r => r.UserId == me);
        return new TrainingDto(s.Id, s.SeriesId, s.TeamId, teamName, s.Title, s.StartsAtUtc, s.EndsAtUtc, s.VenueId, s.Location, s.Capacity,
            s.ConfirmedCount, s.PendingCount, s.Notes, s.Status.ToString(), s.CancelReason, mine?.Status.ToString(), mine?.Id);
    }
}

/// <summary>What players (children) and parents see: the trainings of their teams, and their own registration.</summary>
[Route(ApiRoutes.V1 + "/trainings")]
[Authorize]
[Tags("Training")]
internal sealed class TrainingController(
    TrainingDbContext db, TrainingService service, IIdentityApi identity, IClubApi club, ICurrentUser user, TimeProvider clock) : ApiControllerBase
{
    [HttpQuery]
    public async Task<IActionResult> Query([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] TrainingQuery? query, CancellationToken ct)
    {
        query ??= new(null, null, null, null, null, null);

        // My teams, and those of the players of my family (a parent follows their children's trainings).
        var people = new List<Guid> { user.UserId };
        if (user.FamilyId is { } family) people.AddRange(await identity.GetUserIdsOfFamilyAsync(family, ct));
        var teamIds = new HashSet<Guid>();
        foreach (var p in people.Distinct()) teamIds.UnionWith(await identity.GetTeamIdsOfUserAsync(p, ct));
        if (query.TeamId is { } only) teamIds.IntersectWith([only]);

        var from = Dates.ToUtc(query.From) ?? clock.GetUtcNow().UtcDateTime;
        var q = db.Sessions.AsNoTracking().Include(s => s.Registrations)
            .Where(s => teamIds.Contains(s.TeamId) && s.StartsAtUtc >= from);
        if (Dates.ToUtc(query.To) is { } to) q = q.Where(s => s.StartsAtUtc <= to);
        if (query.IncludeCancelled != true) q = q.Where(s => s.Status == SessionStatus.Scheduled);

        var total = await q.CountAsync(ct);
        var page = await q.OrderBy(s => s.StartsAtUtc).Skip(Paging.Skip(query.Skip)).Take(Paging.Take(query.Take, 50, 200)).ToListAsync(ct);
        var names = await club.GetTeamNamesAsync(page.Select(s => s.TeamId), ct);
        return Ok(new PagedResult<TrainingDto>(total, page.Select(s => s.ToDto(names.GetValueOrDefault(s.TeamId), user.UserId)).ToList()));
    }

    /// <summary>Do I coach a team? The app shows the coach screen only to coaches (and admins).</summary>
    [HttpGet("coaching")]
    public async Task<IActionResult> Coaching(CancellationToken ct)
    {
        var teams = await club.GetTeamIdsCoachedByAsync(user.UserId, ct);
        return Ok(new { isCoach = teams.Count > 0 || user.IsInRole(Policies.Admin), teamIds = teams });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var s = await db.Sessions.AsNoTracking().Include(x => x.Registrations).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return TrainingErrors.SessionNotFound.ToProblem();
        var names = await club.GetTeamNamesAsync([s.TeamId], ct);
        return Ok(s.ToDto(names.GetValueOrDefault(s.TeamId), user.UserId));
    }

    /// <summary>The player asks to join: the registration is Pending until the coach confirms.</summary>
    [HttpPost("{id:guid}/register")]
    public async Task<IActionResult> Register(Guid id, CancellationToken ct)
    {
        var r = await service.RegisterAsync(id, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }

    [HttpDelete("{id:guid}/register")]
    public async Task<IActionResult> Withdraw(Guid id, CancellationToken ct)
    {
        var r = await service.WithdrawAsync(id, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }
}

/// <summary>The coach's side (whoever coaches the team, any role, or an admin): create the period, confirm or refuse registrations.</summary>
[Route(ApiRoutes.V1 + "/staff/trainings")]
[Authorize]   // the coach of a team can be anyone: each action checks the team's coach (or an admin)
[Tags("Training (coach)")]
internal sealed class TrainingCoachController(
    TrainingDbContext db, TrainingService service, IIdentityApi identity, IClubApi club, ICurrentUser user, TimeProvider clock) : ApiControllerBase
{
    /// <summary>Creates a recurrence: a period, weekdays, a start time and a location. Sessions are generated.</summary>
    [HttpPost("series")]
    public async Task<IActionResult> CreateSeries(SeriesRequest request, CancellationToken ct)
    {
        var r = await service.CreateSeriesAsync(request, ct);
        return r.IsSuccess ? Created($"/api/v1/staff/trainings/series/{r.Value.SeriesId}", r.Value) : r.Error.ToProblem();
    }

    [HttpPost("series/{id:guid}/cancel")]
    public async Task<IActionResult> CancelSeries(Guid id, CancelRequest? request, CancellationToken ct)
    {
        var r = await service.CancelSeriesAsync(id, request?.Reason, ct);
        return r.IsSuccess ? Ok(new { cancelled = r.Value }) : r.Error.ToProblem();
    }

    /// <summary>Sessions of the teams I coach (all teams for an admin), with the pending count.</summary>
    [HttpQuery("sessions")]
    public async Task<IActionResult> Sessions([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] TrainingQuery? query, CancellationToken ct)
    {
        query ??= new(null, null, null, null, null, null);
        var teams = await CoachedTeamsAsync(ct);
        var from = Dates.ToUtc(query.From) ?? clock.GetUtcNow().UtcDateTime;
        var q = db.Sessions.AsNoTracking().Include(s => s.Registrations).Where(s => s.StartsAtUtc >= from);
        if (teams is not null) q = q.Where(s => teams.Contains(s.TeamId));
        if (query.TeamId is { } team) q = q.Where(s => s.TeamId == team);
        if (Dates.ToUtc(query.To) is { } to) q = q.Where(s => s.StartsAtUtc <= to);
        if (query.IncludeCancelled != true) q = q.Where(s => s.Status == SessionStatus.Scheduled);

        var total = await q.CountAsync(ct);
        var page = await q.OrderBy(s => s.StartsAtUtc).Skip(Paging.Skip(query.Skip)).Take(Paging.Take(query.Take, 50, 200)).ToListAsync(ct);
        var names = await club.GetTeamNamesAsync(page.Select(s => s.TeamId), ct);
        return Ok(new PagedResult<TrainingDto>(total, page.Select(s => s.ToDto(names.GetValueOrDefault(s.TeamId), null)).ToList()));
    }

    [HttpGet("sessions/{id:guid}/registrations")]
    public async Task<IActionResult> Roster(Guid id, CancellationToken ct)
    {
        var s = await db.Sessions.AsNoTracking().Include(x => x.Registrations).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return TrainingErrors.SessionNotFound.ToProblem();
        if (await service.EnsureCoachAsync(s.TeamId, ct) is { IsSuccess: false } denied) return denied.Error.ToProblem();
        var names = await identity.GetUserNamesAsync(s.Registrations.Select(r => r.UserId), ct);
        return Ok(s.Registrations.OrderBy(r => r.RequestedAtUtc)
            .Select(r => new RegistrationDto(r.Id, r.UserId, names.GetValueOrDefault(r.UserId, "?"), r.Status.ToString(), r.RequestedAtUtc, r.DecidedAtUtc)));
    }

    /// <summary>Everything waiting for an answer, soonest session first.</summary>
    [HttpQuery("pending")]
    public async Task<IActionResult> Pending(CancellationToken ct)
    {
        var teams = await CoachedTeamsAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var q = db.Sessions.AsNoTracking().Include(s => s.Registrations)
            .Where(s => s.Status == SessionStatus.Scheduled && s.StartsAtUtc > now && s.Registrations.Any(r => r.Status == RegistrationStatus.Pending));
        if (teams is not null) q = q.Where(s => teams.Contains(s.TeamId));
        var sessions = await q.OrderBy(s => s.StartsAtUtc).Take(200).ToListAsync(ct);

        var names = await identity.GetUserNamesAsync(sessions.SelectMany(s => s.Registrations).Select(r => r.UserId), ct);
        var teamNames = await club.GetTeamNamesAsync(sessions.Select(s => s.TeamId), ct);
        return Ok(sessions.SelectMany(s => s.Registrations.Where(r => r.Status == RegistrationStatus.Pending).OrderBy(r => r.RequestedAtUtc)
            .Select(r => new PendingDto(r.Id, s.Id, s.TeamId, teamNames.GetValueOrDefault(s.TeamId), s.Title, s.StartsAtUtc,
                r.UserId, names.GetValueOrDefault(r.UserId, "?"), r.RequestedAtUtc))));
    }

    [HttpPost("registrations/{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct)
    {
        var r = await service.DecideAsync(id, confirm: true, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }

    [HttpPost("registrations/{id:guid}/decline")]
    public async Task<IActionResult> Decline(Guid id, CancellationToken ct)
    {
        var r = await service.DecideAsync(id, confirm: false, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }

    [HttpPut("sessions/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, SessionUpdateRequest request, CancellationToken ct)
    {
        var r = await service.UpdateSessionAsync(id, request, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }

    [HttpPost("sessions/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelRequest? request, CancellationToken ct)
    {
        var r = await service.CancelSessionAsync(id, request?.Reason, ct);
        return r.IsSuccess ? NoContent() : r.Error.ToProblem();
    }

    /// <summary>Null = every team (admin); otherwise the teams this staff member coaches.</summary>
    private async Task<IReadOnlyList<Guid>?> CoachedTeamsAsync(CancellationToken ct) =>
        user.IsInRole(Policies.Admin) ? null : await club.GetTeamIdsCoachedByAsync(user.UserId, ct);
}
