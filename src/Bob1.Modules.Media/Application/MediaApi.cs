using Bob1.Shared.Contracts.Media;

namespace Bob1.Modules.Media.Application;

internal sealed class MediaApi(MediaDbContext db) : IMediaApi
{
    public async Task<IReadOnlyDictionary<Guid, MediaInfo>> GetInfoAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0) return new Dictionary<Guid, MediaInfo>();
        // The Data column is never read here.
        var rows = await db.Files.AsNoTracking().Where(f => wanted.Contains(f.Id))
            .Select(f => new { f.Id, f.OwnerUserId, f.Kind, f.ContentType, f.FileName, f.SizeBytes }).ToListAsync(ct);
        return rows.ToDictionary(f => f.Id, f => new MediaInfo(f.Id, f.OwnerUserId, f.Kind.ToString(), f.ContentType, f.FileName, f.SizeBytes));
    }

    public async Task DeleteAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count > 0) await db.Files.Where(f => wanted.Contains(f.Id)).ExecuteDeleteAsync(ct);
    }
}
