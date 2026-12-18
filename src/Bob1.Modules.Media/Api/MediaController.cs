using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Bob1.Modules.Media.Api;

internal sealed record MediaDto(Guid Id, string Kind, string ContentType, string FileName, long SizeBytes);

[Route(ApiRoutes.V1 + "/media")]
[Tags("Media")]
internal sealed class MediaController(MediaDbContext db, ICurrentUser user, TimeProvider clock) : ApiControllerBase
{
    private const long RequestLimit = 65L * 1024 * 1024;

    /// <summary>
    /// Uploads a picture, a GIF, a video or any ordinary file (multipart, field "file"; 20 MB for a file, 60 MB for a video).
    /// Pictures, videos and PDFs are identified by their content, other files by their extension; programs and web pages are refused.
    /// Returns its id: put it in a message, or set it as a profile or group picture.
    /// </summary>
    [HttpPost]
    [Authorize]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = RequestLimit)]
    public async Task<IActionResult> Upload(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return Error.Validation("file.required", "No file received.").ToProblem();
        if (file.Length > MediaSniffer.MaxVideoBytes) return Error.Validation("file.too_large", "This file is too large.").ToProblem();

        await using var stream = file.OpenReadStream();
        var data = new byte[file.Length];
        await stream.ReadExactlyAsync(data, ct);

        // Pictures, GIFs, videos and PDFs are identified by their content. Any other file (Word, Excel, zip, text…) is sent as a plain
        // download, typed from its extension; programs and web pages are refused.
        var detected = MediaSniffer.Detect(data);
        (MediaKind Kind, string ContentType) d;
        if (detected is { } found) d = found;
        else if (MediaSniffer.IsBlockedFileName(file.FileName))
            return Error.Validation("file.blocked", "This type of file cannot be sent (programs, scripts and web pages are refused).").ToProblem();
        else d = (MediaKind.File, MediaSniffer.ContentTypeForFileName(file.FileName));
        if (data.Length > MediaSniffer.LimitFor(d.Kind))
            return Error.Validation("file.too_large", $"This {d.Kind.ToString().ToLowerInvariant()} is too large (limit {MediaSniffer.LimitFor(d.Kind) / (1024 * 1024)} MB).").ToProblem();

        var media = MediaFile.Create(user.UserId, d.Kind, d.ContentType, MediaSniffer.CleanFileName(file.FileName, d.ContentType), data, clock.GetUtcNow().UtcDateTime);
        db.Files.Add(media);
        await db.SaveChangesAsync(ct);
        return Created($"/api/v1/media/{media.Id}", new MediaDto(media.Id, media.Kind.ToString(), media.ContentType, media.FileName, media.SizeBytes));
    }

    /// <summary>
    /// The file itself. Open without a token on purpose: the id is a random 128-bit value that only people in the conversation (or
    /// looking at the profile) are given, so a picture can be shown by the image loader and a video opened by the player.
    /// </summary>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        // A file that is not a picture or a video is only ever downloaded, and nothing in it may run in the API's own origin.
        if (f.Kind == MediaKind.File) Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        Response.Headers[HeaderNames.CacheControl] = "public, max-age=31536000, immutable";   // a file never changes: a new picture is a new id
        var etag = new EntityTagHeaderValue($"\"{f.Id:N}\"");
        // Pictures and videos play inline; anything else downloads.
        return f.Kind == MediaKind.File
            ? File(f.Data, f.ContentType, f.FileName, new DateTimeOffset(f.CreatedAtUtc, TimeSpan.Zero), etag, enableRangeProcessing: true)
            : File(f.Data, f.ContentType, new DateTimeOffset(f.CreatedAtUtc, TimeSpan.Zero), etag, enableRangeProcessing: true);
    }

    [HttpDelete("{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var owner = await db.Files.AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.OwnerUserId).SingleOrDefaultAsync(ct);
        if (owner is null) return NotFound();
        if (owner != user.UserId && !user.IsInRole(Policies.Admin)) return Error.Forbidden("media.not_yours", "You can only delete your own files.").ToProblem();
        await db.Files.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        return NoContent();
    }
}
