using Bob1.Shared.Contracts.Privacy;

namespace Bob1.Modules.Media.Application;

internal sealed class MediaPersonalData(MediaDbContext db) : IPersonalDataContributor
{
    public string Section => "media";

    public async Task<object> ExportAsync(PersonalDataSubject s, CancellationToken ct) =>
        new { files = await db.Files.AsNoTracking().Where(f => f.OwnerUserId == s.UserId).OrderBy(f => f.CreatedAtUtc)
            .Select(f => new { f.Id, Kind = f.Kind.ToString(), f.ContentType, f.FileName, f.SizeBytes, f.CreatedAtUtc }).ToListAsync(ct) };

    public async Task EraseAsync(PersonalDataSubject s, CancellationToken ct) =>
        await db.Files.Where(f => f.OwnerUserId == s.UserId).ExecuteDeleteAsync(ct);
}
