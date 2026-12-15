using Bob1.Shared.Contracts.Privacy;

namespace Bob1.Modules.Training.Application;

internal sealed class TrainingPersonalData(TrainingDbContext db) : IPersonalDataContributor
{
    public string Section => "training";

    public async Task<object> ExportAsync(PersonalDataSubject s, CancellationToken ct)
    {
        var registrations = await db.Registrations.AsNoTracking().Where(r => r.UserId == s.UserId)
            .Join(db.Sessions, r => r.SessionId, x => x.Id, (r, x) => new { x.Title, x.StartsAtUtc, Status = r.Status.ToString(), r.RequestedAtUtc, r.DecidedAtUtc })
            .OrderBy(x => x.StartsAtUtc).ToListAsync(ct);
        return new { registrations };
    }

    public async Task EraseAsync(PersonalDataSubject s, CancellationToken ct)
    {
        await db.Registrations.Where(r => r.UserId == s.UserId).ExecuteDeleteAsync(ct);
        // Decisions a deleted coach took stay (the player's history), without the name.
        await db.Registrations.Where(r => r.DecidedByUserId == s.UserId)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.DecidedByUserId, (Guid?)Guid.Empty), ct);
    }
}
