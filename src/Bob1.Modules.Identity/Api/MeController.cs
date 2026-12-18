using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Bob1.Modules.Identity.Api;

internal sealed record UpdateProfileRequest(string FirstName, string LastName);
internal sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
internal sealed record AvatarRequest(Guid MediaId);

[Route(ApiRoutes.V1 + "/me")]
[Authorize]
[Tags("Me")]
internal sealed class MeController(IdentityDbContext db, IPasswordHasher<Domain.User> hasher, ICurrentUser user, TimeProvider clock, PeopleNotices notices)
    : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var u = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == user.UserId, ct);
        return u is null ? Error.NotFound("user.not_found", "User not found.").ToProblem() : Ok(u.ToDto());
    }

    [HttpPut]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest r, CancellationToken ct)
    {
        if (Guard.First(Guard.NotBlank(r.FirstName, "first_name", 100), Guard.NotBlank(r.LastName, "last_name", 100)) is { } err)
            return err.ToProblem();
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == user.UserId, ct);
        if (u is null) return Error.NotFound("user.not_found", "User not found.").ToProblem();
        u.SetName(r.FirstName.Trim(), r.LastName.Trim());
        await db.SaveChangesAsync(ct);
        return Ok(u.ToDto());
    }

    /// <summary>Sets my profile picture to a picture I uploaded (POST /media). Without one the app shows my initials.</summary>
    [HttpPut("avatar")]
    public async Task<IActionResult> SetAvatar(AvatarRequest r, [FromServices] Bob1.Shared.Contracts.Media.IMediaApi media, CancellationToken ct)
    {
        var info = (await media.GetInfoAsync([r.MediaId], ct)).GetValueOrDefault(r.MediaId);
        if (info is null || info.OwnerUserId != user.UserId || info.Kind != "Image")
            return Error.Validation("avatar.invalid", "The profile picture must be a picture you uploaded.").ToProblem();
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == user.UserId, ct);
        if (u is null) return Error.NotFound("user.not_found", "User not found.").ToProblem();

        var previous = u.AvatarMediaId;
        u.SetAvatar(r.MediaId);
        await db.SaveChangesAsync(ct);
        if (previous is { } old && old != r.MediaId) await media.DeleteAsync([old], ct);
        return Ok(u.ToDto());
    }

    [HttpDelete("avatar")]
    public async Task<IActionResult> RemoveAvatar([FromServices] Bob1.Shared.Contracts.Media.IMediaApi media, CancellationToken ct)
    {
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == user.UserId, ct);
        if (u is null) return Error.NotFound("user.not_found", "User not found.").ToProblem();
        var previous = u.AvatarMediaId;
        u.SetAvatar(null);
        await db.SaveChangesAsync(ct);
        if (previous is { } old) await media.DeleteAsync([old], ct);
        return Ok(u.ToDto());
    }

    [HttpPut("password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest r, CancellationToken ct)
    {
        if (r.NewPassword is null || r.NewPassword.Length < 8)
            return Error.Validation("password.too_short", "Password must be at least 8 characters.").ToProblem();

        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == user.UserId, ct);
        if (u is null) return Error.NotFound("user.not_found", "User not found.").ToProblem();
        if (hasher.VerifyHashedPassword(u, u.PasswordHash, r.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
            return Error.Validation("password.incorrect", "Current password is incorrect.").ToProblem();

        u.SetPasswordHash(hasher.HashPassword(u, r.NewPassword));

        // Sign out everywhere: revoke all active refresh tokens.
        var now = clock.GetUtcNow().UtcDateTime;
        var tokens = await db.RefreshTokens.Where(t => t.UserId == u.Id && t.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var t in tokens) t.Revoke(now);
        foreach (var c in await db.BiometricCredentials.Where(c => c.UserId == u.Id && c.RevokedAtUtc == null).ToListAsync(ct)) c.Revoke(now);

        await db.SaveChangesAsync(ct);
        await notices.PasswordChangedAsync(u.Id, ct);
        return NoContent();
    }
}
