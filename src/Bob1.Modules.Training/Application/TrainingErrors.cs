namespace Bob1.Modules.Training.Application;

internal static class TrainingErrors
{
    public static readonly Error TeamNotFound = Error.NotFound("team.not_found", "Team not found.");
    public static readonly Error SessionNotFound = Error.NotFound("training.session_not_found", "Training session not found.");
    public static readonly Error SeriesNotFound = Error.NotFound("training.series_not_found", "Training series not found.");
    public static readonly Error RegistrationNotFound = Error.NotFound("training.registration_not_found", "Registration not found.");
    public static readonly Error SessionCancelled = Error.Conflict("training.cancelled", "This training has been cancelled.");
    public static readonly Error SessionStarted = Error.Conflict("training.already_started", "This training has already started.");
    public static readonly Error NotInTeam = Error.Forbidden("training.not_in_team", "You are not a player of this team.");
    public static readonly Error NotCoach = Error.Forbidden("training.not_coach", "Only the coach of this team (or an admin) can do this.");
    public static readonly Error Contention = Error.Conflict("training.contention", "Too many simultaneous requests, please retry.");
}
