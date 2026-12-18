namespace Bob1.Shared.Contracts.Media;

/// <summary>Uploaded files (profile pictures, chat attachments). Other modules store only a media id and ask this module about it.</summary>
public interface IMediaApi
{
    /// <summary>What these files are (the ones that exist).</summary>
    Task<IReadOnlyDictionary<Guid, MediaInfo>> GetInfoAsync(IEnumerable<Guid> ids, CancellationToken ct);

    /// <summary>Deletes files for good (a replaced picture, a deleted message). Unknown ids are ignored.</summary>
    Task DeleteAsync(IEnumerable<Guid> ids, CancellationToken ct);
}

/// <param name="Kind">"Image" (including GIF), "Video" or "File".</param>
public sealed record MediaInfo(Guid Id, Guid OwnerUserId, string Kind, string ContentType, string FileName, long SizeBytes);
