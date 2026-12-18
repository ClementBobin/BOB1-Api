namespace Bob1.Modules.Media.Domain;

internal enum MediaKind { Image, Video, File }

/// <summary>An uploaded file, kept in the database (no disk to mount or lose on a redeploy).</summary>
internal sealed class MediaFile
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OwnerUserId { get; private set; }
    public MediaKind Kind { get; private set; }
    /// <summary>Decided by the server from the file's first bytes, never from what the client declared.</summary>
    public string ContentType { get; private set; } = default!;
    public string FileName { get; private set; } = default!;
    public long SizeBytes { get; private set; }
    public byte[] Data { get; private set; } = default!;
    public DateTime CreatedAtUtc { get; private set; }

    private MediaFile() { }

    public static MediaFile Create(Guid ownerUserId, MediaKind kind, string contentType, string fileName, byte[] data, DateTime nowUtc) =>
        new() { OwnerUserId = ownerUserId, Kind = kind, ContentType = contentType, FileName = fileName, SizeBytes = data.Length, Data = data, CreatedAtUtc = nowUtc };
}
