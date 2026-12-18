using Bob1.Shared.Contracts.Club;
using Bob1.Shared.Contracts.Identity;
using Bob1.Shared.Contracts.Media;

namespace Bob1.Modules.Messaging.Application;

internal sealed class ConversationService(
    MessagingDbContext db, IIdentityApi identity, IClubApi club, IMediaApi media, ChatPublisher publisher,
    ICurrentUser user, TimeProvider clock)
{
    private const int MaxMembers = 100;

    public async Task<Result<Guid>> OpenDirectAsync(Guid targetId, CancellationToken ct)
    {
        if (targetId == user.UserId) return MessagingErrors.SelfConversation;
        if (await identity.GetMemberAsync(targetId, ct) is null) return MessagingErrors.UserNotFound;

        var key = Conversation.KeyOf(user.UserId, targetId);
        var existing = await db.Conversations.AsNoTracking().Where(c => c.DirectKey == key).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (existing is { } id) return id;

        var created = Conversation.CreateDirect(user.UserId, targetId, clock.GetUtcNow().UtcDateTime);
        db.Conversations.Add(created);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)   // both people opened it at the same time: the unique key kept one
        {
            db.ChangeTracker.Clear();
            return await db.Conversations.AsNoTracking().Where(c => c.DirectKey == key).Select(c => c.Id).SingleAsync(ct);
        }
        await publisher.PublishAsync([targetId], "conversation", new { id = created.Id }, ct);
        return created.Id;
    }

    public async Task<Result<Guid>> CreateGroupAsync(string title, IReadOnlyCollection<Guid> memberIds, CancellationToken ct)
    {
        if (Guard.NotBlank(title, "title", 80) is { } invalid) return invalid;
        var members = memberIds.Distinct().Where(m => m != user.UserId).ToList();
        if (members.Count == 0) return Error.Validation("members.required", "A group needs at least one other member.");
        if (members.Count >= MaxMembers) return Error.Validation("members.too_many", $"A group is limited to {MaxMembers} members.");
        if ((await identity.GetUserNamesAsync(members, ct)).Count != members.Count) return MessagingErrors.UserNotFound;

        var group = Conversation.CreateGroup(title.Trim(), null, user.UserId, members, clock.GetUtcNow().UtcDateTime);
        db.Conversations.Add(group);
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(members, "conversation", new { id = group.Id }, ct);
        return group.Id;
    }

    /// <summary>The team's group (coach or admin only): its players and its coach. Calling it again adds the players who joined since.</summary>
    public async Task<Result<Guid>> SyncTeamGroupAsync(Guid teamId, CancellationToken ct)
    {
        var team = await club.GetTeamAsync(teamId, ct);
        if (team is null) return Error.NotFound("team.not_found", "Team not found.");
        if (!user.IsInRole(Policies.Admin) && team.CoachUserId != user.UserId)
            return Error.Forbidden("chat.not_coach", "Only the coach of this team (or an admin) can create its group.");
        if (!team.UsesApp) return Error.Conflict("team.not_using_app", "This team does not use the app: it has no chat group.");

        var members = (await identity.GetPlayerIdsByTeamsAsync([teamId], ct)).ToList();
        if (team.CoachUserId is { } coach) members.Add(coach);
        var now = clock.GetUtcNow().UtcDateTime;

        var group = await db.Conversations.Include(c => c.Participants).SingleOrDefaultAsync(c => c.TeamId == teamId, ct);
        var added = new List<Guid>();
        if (group is null)
        {
            group = Conversation.CreateGroup(team.Name, teamId, user.UserId, members, now);
            db.Conversations.Add(group);
            added.AddRange(members);
        }
        else
        {
            foreach (var m in members.Distinct()) if (group.AddMember(m, now)) added.Add(m);
        }
        if (team.CoachUserId is { } c) group.Active(c)?.MakeAdmin();
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(added, "conversation", new { id = group.Id }, ct);
        return group.Id;
    }

    public async Task<Result> RenameAsync(Guid id, string title, CancellationToken ct)
    {
        if (Guard.NotBlank(title, "title", 80) is { } invalid) return invalid;
        var (conv, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        if (conv!.Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        if (!me!.IsAdmin) return MessagingErrors.NotGroupAdmin;

        conv.Rename(title.Trim());
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(conv.ActiveUserIds, "conversation", new { id }, ct);
        return Result.Success();
    }

    /// <summary>A group admin sets the group's picture (a picture they uploaded); null removes it.</summary>
    public async Task<Result> SetPictureAsync(Guid id, Guid? mediaId, CancellationToken ct)
    {
        var (conv, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        if (conv!.Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        if (!me!.IsAdmin) return MessagingErrors.NotGroupAdmin;
        if (mediaId is { } m)
        {
            var info = (await media.GetInfoAsync([m], ct)).GetValueOrDefault(m);
            if (info is null || info.OwnerUserId != user.UserId || info.Kind != "Image")
                return Error.Validation("picture.invalid", "The group picture must be a picture you uploaded.");
        }

        var previous = conv.PictureMediaId;
        conv.SetPicture(mediaId);
        await db.SaveChangesAsync(ct);
        if (previous is { } old && old != mediaId) await media.DeleteAsync([old], ct);
        await publisher.PublishAsync(conv.ActiveUserIds, "conversation", new { id }, ct);
        return Result.Success();
    }

    public async Task<Result> AddMembersAsync(Guid id, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var (conv, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        if (conv!.Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        if (!me!.IsAdmin) return MessagingErrors.NotGroupAdmin;

        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return Error.Validation("members.required", "No member to add.");
        if (conv.ActiveUserIds.Count() + ids.Count > MaxMembers) return Error.Validation("members.too_many", $"A group is limited to {MaxMembers} members.");
        if ((await identity.GetUserNamesAsync(ids, ct)).Count != ids.Count) return MessagingErrors.UserNotFound;

        var now = clock.GetUtcNow().UtcDateTime;
        var added = ids.Where(u => conv.AddMember(u, now)).ToList();
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(conv.ActiveUserIds, "conversation", new { id }, ct);
        return Result.Success();
    }

    /// <summary>A group admin removes someone, or anyone leaves (userId == me).</summary>
    public async Task<Result> RemoveMemberAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var (conv, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        if (conv!.Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        if (userId != user.UserId && !me!.IsAdmin) return MessagingErrors.NotGroupAdmin;

        var before = conv.ActiveUserIds.ToList();
        if (!conv.RemoveMember(userId, clock.GetUtcNow().UtcDateTime)) return MessagingErrors.NotAMember;
        await db.SaveChangesAsync(ct);
        await publisher.PublishAsync(before, "conversation", new { id }, ct);
        return Result.Success();
    }

    public async Task<Result> SetMutedAsync(Guid id, bool muted, CancellationToken ct)
    {
        var (_, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        me!.SetMuted(muted);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> MarkReadAsync(Guid id, CancellationToken ct)
    {
        var (_, me, error) = await LoadAsync(id, ct);
        if (error is not null) return error;
        me!.MarkRead(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task<(Conversation? Conv, Participant? Me, Error? Error)> LoadAsync(Guid id, CancellationToken ct)
    {
        var conv = await db.Conversations.Include(c => c.Participants).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (conv is null) return (null, null, MessagingErrors.ConversationNotFound);
        var me = conv.Active(user.UserId);
        return me is null ? (null, null, MessagingErrors.NotAMember) : (conv, me, null);
    }
}
