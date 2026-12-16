using Bob1.Modules.Training.Domain;
using TrainingErrors = Bob1.Modules.Training.Application.TrainingErrors;

namespace Bob1.Tests;

public class TrainingDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    private static TrainingSession Session(int? capacity = null, DateTime? starts = null) =>
        TrainingSession.Create(null, Guid.NewGuid(), "Entraînement", starts ?? Now.AddDays(2), (starts ?? Now.AddDays(2)).AddHours(1.5), null, "Gymnase", capacity, null);

    [Fact]
    public void A_series_generates_one_session_per_selected_weekday_of_the_period()
    {
        // Mon 14 Dec → Sun 27 Dec 2026, Mondays and Wednesdays: 14, 16, 21, 23.
        var series = TrainingSeries.Create(Guid.NewGuid(), "U13", null, "Gymnase", new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 27),
            Weekdays.Monday | Weekdays.Wednesday, new TimeOnly(18, 0), 90, null, null, Guid.NewGuid(), Now);

        var sessions = series.GenerateSessions();

        Assert.Equal(4, sessions.Count);
        Assert.All(sessions, s => Assert.Equal(series.Id, s.SeriesId));
        Assert.All(sessions, s => Assert.Equal(TimeSpan.FromMinutes(90), s.EndsAtUtc - s.StartsAtUtc));
        Assert.Equal(sessions.OrderBy(s => s.StartsAtUtc).ToList(), sessions);
    }

    [Fact]
    public void Weekday_names_are_parsed_and_invalid_ones_rejected()
    {
        Assert.True(WeekdaysExtensions.TryParse(["monday", "FRIDAY"], out var days));
        Assert.Equal(Weekdays.Monday | Weekdays.Friday, days);
        Assert.False(WeekdaysExtensions.TryParse(["Funday"], out _));
        Assert.False(WeekdaysExtensions.TryParse([], out _));
    }

    [Fact]
    public void A_registration_waits_for_the_coach()
    {
        var session = Session();
        var player = Guid.NewGuid();

        var registered = session.Register(player, Now);

        Assert.True(registered.IsSuccess);
        Assert.Equal(RegistrationStatus.Pending, registered.Value.Status);
        Assert.Equal(0, session.ConfirmedCount);
        Assert.Equal(1, session.PendingCount);
    }

    [Fact]
    public void Registering_twice_is_refused()
    {
        var session = Session();
        var player = Guid.NewGuid();
        session.Register(player, Now);

        Assert.Equal("training.already_registered", session.Register(player, Now).Error.Code);
    }

    [Fact]
    public void The_coach_confirms_until_the_session_is_full()
    {
        var session = Session(capacity: 1);
        var first = session.Register(Guid.NewGuid(), Now).Value;
        var second = session.Register(Guid.NewGuid(), Now).Value;
        var coach = Guid.NewGuid();

        Assert.True(session.Confirm(first.Id, coach, Now).IsSuccess);
        Assert.Equal("training.full", session.Confirm(second.Id, coach, Now).Error.Code);
        Assert.Equal(RegistrationStatus.Confirmed, first.Status);
        Assert.Equal(RegistrationStatus.Pending, second.Status);
    }

    [Fact]
    public void A_declined_player_cannot_ask_again_but_a_withdrawn_one_can()
    {
        var session = Session();
        var declined = Guid.NewGuid();
        var withdrawn = Guid.NewGuid();
        var coach = Guid.NewGuid();
        session.Decline(session.Register(declined, Now).Value.Id, coach, Now);
        session.Register(withdrawn, Now);
        session.Withdraw(withdrawn, Now);

        Assert.Equal("training.declined", session.Register(declined, Now).Error.Code);
        var again = session.Register(withdrawn, Now);
        Assert.True(again.IsSuccess);
        Assert.Equal(RegistrationStatus.Pending, again.Value.Status);
    }

    [Fact]
    public void A_cancelled_or_started_session_takes_no_registration()
    {
        var cancelled = Session();
        cancelled.Cancel("Salle fermée");
        Assert.Same(TrainingErrors.SessionCancelled, cancelled.Register(Guid.NewGuid(), Now).Error);

        var started = Session(starts: Now.AddMinutes(-5));
        Assert.Same(TrainingErrors.SessionStarted, started.Register(Guid.NewGuid(), Now).Error);
    }

    [Fact]
    public void The_capacity_cannot_drop_below_the_confirmed_players()
    {
        var session = Session(capacity: 5);
        var r = session.Register(Guid.NewGuid(), Now).Value;
        session.Confirm(r.Id, Guid.NewGuid(), Now);

        var update = session.Update(session.StartsAtUtc, session.EndsAtUtc, null, "Gymnase", 0, null);

        Assert.Equal("training.capacity_below_confirmed", update.Error.Code);
    }
}
