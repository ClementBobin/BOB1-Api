namespace Bob1.Modules.Training.Domain;

internal enum SessionStatus { Scheduled, Cancelled }

/// <summary>Pending = the child asked to come, the coach has not answered yet.</summary>
internal enum RegistrationStatus { Pending, Confirmed, Declined, Cancelled }

[Flags]
internal enum Weekdays { None = 0, Monday = 1, Tuesday = 2, Wednesday = 4, Thursday = 8, Friday = 16, Saturday = 32, Sunday = 64 }

internal static class WeekdaysExtensions
{
    public static Weekdays Of(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => Weekdays.Monday, DayOfWeek.Tuesday => Weekdays.Tuesday, DayOfWeek.Wednesday => Weekdays.Wednesday,
        DayOfWeek.Thursday => Weekdays.Thursday, DayOfWeek.Friday => Weekdays.Friday, DayOfWeek.Saturday => Weekdays.Saturday,
        _ => Weekdays.Sunday
    };

    public static string[] ToNames(this Weekdays w) =>
        Enum.GetValues<Weekdays>().Where(d => d != Weekdays.None && w.HasFlag(d)).Select(d => d.ToString()).ToArray();

    public static bool TryParse(IEnumerable<string>? names, out Weekdays days)
    {
        days = Weekdays.None;
        foreach (var n in names ?? [])
        {
            if (!Enum.TryParse<Weekdays>(n, ignoreCase: true, out var d) || d == Weekdays.None) return false;
            days |= d;
        }
        return days != Weekdays.None;
    }
}

/// <summary>
/// The recurrence of a team's training: a period (first → last day), the weekdays and a start time, at a location.
/// Its sessions are generated once, then each one lives on its own (cancel, move, change the place).
/// </summary>
internal sealed class TrainingSeries
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TeamId { get; private set; }
    public string Title { get; private set; } = default!;
    public Guid? VenueId { get; private set; }
    public string Location { get; private set; } = default!;
    public DateOnly FirstDate { get; private set; }
    public DateOnly LastDate { get; private set; }
    public Weekdays Days { get; private set; }
    public TimeOnly StartTime { get; private set; }
    public int DurationMinutes { get; private set; }
    public int? Capacity { get; private set; }
    public string? Notes { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public bool IsCancelled { get; private set; }

    private TrainingSeries() { }

    public static TrainingSeries Create(Guid teamId, string title, Guid? venueId, string location, DateOnly first, DateOnly last,
        Weekdays days, TimeOnly start, int durationMinutes, int? capacity, string? notes, Guid createdBy, DateTime nowUtc) =>
        new()
        {
            TeamId = teamId, Title = title, VenueId = venueId, Location = location, FirstDate = first, LastDate = last, Days = days,
            StartTime = start, DurationMinutes = durationMinutes, Capacity = capacity, Notes = notes, CreatedByUserId = createdBy,
            CreatedAtUtc = nowUtc
        };

    public void MarkCancelled() => IsCancelled = true;

    /// <summary>One session per matching weekday of the period (wall-clock time of the club, DST-aware).</summary>
    public List<TrainingSession> GenerateSessions()
    {
        var sessions = new List<TrainingSession>();
        for (var d = FirstDate; d <= LastDate; d = d.AddDays(1))
        {
            if (!Days.HasFlag(WeekdaysExtensions.Of(d.DayOfWeek))) continue;
            var starts = Dates.FromClubLocal(d, StartTime);
            sessions.Add(TrainingSession.Create(Id, TeamId, Title, starts, starts.AddMinutes(DurationMinutes), VenueId, Location, Capacity, Notes));
        }
        return sessions;
    }
}

internal sealed class TrainingSession
{
    private readonly List<TrainingRegistration> _registrations = [];

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid? SeriesId { get; private set; }
    public Guid TeamId { get; private set; }
    public string Title { get; private set; } = default!;
    public DateTime StartsAtUtc { get; private set; }
    public DateTime EndsAtUtc { get; private set; }
    public Guid? VenueId { get; private set; }
    public string Location { get; private set; } = default!;
    public int? Capacity { get; private set; }
    public string? Notes { get; private set; }
    public SessionStatus Status { get; private set; }
    public string? CancelReason { get; private set; }

    public IReadOnlyCollection<TrainingRegistration> Registrations => _registrations;

    private TrainingSession() { }

    public static TrainingSession Create(Guid? seriesId, Guid teamId, string title, DateTime startsUtc, DateTime endsUtc,
        Guid? venueId, string location, int? capacity, string? notes) =>
        new()
        {
            SeriesId = seriesId, TeamId = teamId, Title = title, StartsAtUtc = startsUtc, EndsAtUtc = endsUtc,
            VenueId = venueId, Location = location, Capacity = capacity, Notes = notes
        };

    public int ConfirmedCount => _registrations.Count(r => r.Status == RegistrationStatus.Confirmed);
    public int PendingCount => _registrations.Count(r => r.Status == RegistrationStatus.Pending);

    public Result Update(DateTime startsUtc, DateTime endsUtc, Guid? venueId, string location, int? capacity, string? notes)
    {
        if (Status == SessionStatus.Cancelled) return TrainingErrors.SessionCancelled;
        if (capacity is { } c && c < ConfirmedCount)
            return Error.Conflict("training.capacity_below_confirmed", $"{ConfirmedCount} player(s) are already confirmed.");
        (StartsAtUtc, EndsAtUtc, VenueId, Location, Capacity, Notes) = (startsUtc, endsUtc, venueId, location, capacity, notes);
        return Result.Success();
    }

    public Result Cancel(string? reason)
    {
        if (Status == SessionStatus.Cancelled) return TrainingErrors.SessionCancelled;
        Status = SessionStatus.Cancelled;
        CancelReason = reason;
        return Result.Success();
    }

    /// <summary>A player asks to come: the registration waits for the coach (Pending).</summary>
    public Result<TrainingRegistration> Register(Guid userId, DateTime nowUtc)
    {
        if (Status == SessionStatus.Cancelled) return TrainingErrors.SessionCancelled;
        if (StartsAtUtc <= nowUtc) return TrainingErrors.SessionStarted;

        var existing = _registrations.SingleOrDefault(r => r.UserId == userId);
        if (existing is null)
        {
            var created = TrainingRegistration.Create(Id, userId, nowUtc);
            _registrations.Add(created);
            return created;
        }
        return existing.Status switch
        {
            RegistrationStatus.Cancelled => Reopen(existing, nowUtc),
            RegistrationStatus.Declined => Error.Conflict("training.declined", "The coach declined your registration for this session."),
            _ => Error.Conflict("training.already_registered", "You already registered for this session.")
        };
    }

    private static TrainingRegistration Reopen(TrainingRegistration r, DateTime nowUtc) { r.Reopen(nowUtc); return r; }

    public Result Withdraw(Guid userId, DateTime nowUtc)
    {
        var r = _registrations.SingleOrDefault(x => x.UserId == userId && x.Status is RegistrationStatus.Pending or RegistrationStatus.Confirmed);
        if (r is null) return Error.NotFound("training.not_registered", "You are not registered for this session.");
        if (StartsAtUtc <= nowUtc) return TrainingErrors.SessionStarted;
        r.Decide(RegistrationStatus.Cancelled, r.UserId, nowUtc);
        return Result.Success();
    }

    public Result Confirm(Guid registrationId, Guid coachId, DateTime nowUtc)
    {
        var r = _registrations.SingleOrDefault(x => x.Id == registrationId);
        if (r is null) return TrainingErrors.RegistrationNotFound;
        if (Status == SessionStatus.Cancelled) return TrainingErrors.SessionCancelled;
        if (r.Status is RegistrationStatus.Cancelled) return Error.Conflict("training.registration_cancelled", "The player withdrew.");
        if (r.Status == RegistrationStatus.Confirmed) return Result.Success();
        if (Capacity is { } cap && ConfirmedCount >= cap) return Error.Conflict("training.full", "This session is full.");
        r.Decide(RegistrationStatus.Confirmed, coachId, nowUtc);
        return Result.Success();
    }

    public Result Decline(Guid registrationId, Guid coachId, DateTime nowUtc)
    {
        var r = _registrations.SingleOrDefault(x => x.Id == registrationId);
        if (r is null) return TrainingErrors.RegistrationNotFound;
        if (r.Status == RegistrationStatus.Cancelled) return Error.Conflict("training.registration_cancelled", "The player withdrew.");
        r.Decide(RegistrationStatus.Declined, coachId, nowUtc);
        return Result.Success();
    }
}

internal sealed class TrainingRegistration
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SessionId { get; private set; }
    public Guid UserId { get; private set; }
    public RegistrationStatus Status { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }
    public Guid? DecidedByUserId { get; private set; }

    private TrainingRegistration() { }

    public static TrainingRegistration Create(Guid sessionId, Guid userId, DateTime nowUtc) =>
        new() { SessionId = sessionId, UserId = userId, Status = RegistrationStatus.Pending, RequestedAtUtc = nowUtc };

    public void Reopen(DateTime nowUtc) { Status = RegistrationStatus.Pending; RequestedAtUtc = nowUtc; DecidedAtUtc = null; DecidedByUserId = null; }

    public void Decide(RegistrationStatus status, Guid by, DateTime nowUtc) { Status = status; DecidedByUserId = by; DecidedAtUtc = nowUtc; }
}
