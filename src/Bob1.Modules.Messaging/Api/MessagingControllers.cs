using Bob1.Shared.Contracts.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bob1.Modules.Messaging.Api;

internal sealed record ConversationQuery(string? Search, int? Skip, int? Take);
internal sealed record MessagesQuery(DateTime? BeforeUtc, DateTime? AfterUtc, int? Take);
internal sealed record DirectRequest(Guid UserId);
internal sealed record GroupRequest(string Title, Guid[] MemberIds);
internal sealed record TitleRequest(string Title);
internal sealed record MembersRequest(Guid[] UserIds);
internal sealed record MuteRequest(bool Muted);
internal sealed record TextRequest(string Body, Guid? ReplyToId);
internal sealed record EditRequest(string Body);
internal sealed record ReactionRequest(string Emoji);
internal sealed record VoteRequest(Guid[] OptionIds);

internal sealed record MemberDto(Guid UserId, string Name, bool IsAdmin);
internal sealed record ConversationDto(
    Guid Id, string Kind, string Title, Guid? TeamId, Guid? OtherUserId, int MemberCount, string? LastMessagePreview, Guid? LastMessageSenderId,
    DateTime? LastMessageAtUtc, int UnreadCount, bool IsMuted, bool IAmAdmin);
internal sealed record ConversationDetailDto(ConversationDto Conversation, IReadOnlyList<MemberDto> Members);
internal sealed record ContactDto(Guid UserId, string Name);

/// <summary>Conversations: list, open a direct chat, groups (staff/admin), team groups, members, mute, read.</summary>
[Route(ApiRoutes.V1 + "/conversations")]
[Authorize]
[Tags("Messaging")]
internal sealed class ConversationsController(
    MessagingDbContext db, ConversationService service, MessageViews views, ContactRules contactRules, IIdentityApi identity,
    ICurrentUser user) : ApiControllerBase
{
    [HttpQuery]
    public async Task<IActionResult> List([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ConversationQuery? query, CancellationToken ct)
    {
        query ??= new(null, null, null);
        var mine = db.Participants.AsNoTracking().Where(p => p.UserId == user.UserId && p.LeftAtUtc == null);
        var q = db.Conversations.AsNoTracking().Where(c => mine.Any(p => p.ConversationId == c.Id));
        if (Paging.Pattern(query.Search) is { } pattern) q = q.Where(c => c.Title != null && EF.Functions.ILike(c.Title, pattern, "\\"));

        var total = await q.CountAsync(ct);
        var page = await q.OrderByDescending(c => c.LastMessageAtUtc ?? c.CreatedAtUtc)
            .Skip(Paging.Skip(query.Skip)).Take(Paging.Take(query.Take, 50, 200)).Include(c => c.Participants).ToListAsync(ct);
        return Ok(new PagedResult<ConversationDto>(total, await ToDtosAsync(page, ct)));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var conv = await db.Conversations.AsNoTracking().Include(c => c.Participants).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (conv?.Participants.Any(p => p.UserId == user.UserId && p.LeftAtUtc == null) != true) return MessagingErrors.ConversationNotFound.ToProblem();

        var active = conv.Participants.Where(p => p.LeftAtUtc == null).ToList();
        var names = await identity.GetUserNamesAsync(active.Select(p => p.UserId), ct);
        return Ok(new ConversationDetailDto((await ToDtosAsync([conv], ct))[0],
            active.Select(p => new MemberDto(p.UserId, names.GetValueOrDefault(p.UserId, "?"), p.IsAdmin)).OrderBy(m => m.Name).ToList()));
    }

    /// <summary>People I can start a chat with (my teams, their coaches and families); for the "new message" picker.</summary>
    [HttpQuery("/api/v1/contacts")]
    public async Task<IActionResult> Contacts(CancellationToken ct)
    {
        var ids = user.IsInRole(Policies.Admin)
            ? (await identity.GetUserIdsByDivisionAsync(null, ct)).Where(i => i != user.UserId).ToList()
            : (await contactRules.ContactsAsync(ct)).ToList();
        var names = await identity.GetUserNamesAsync(ids, ct);
        return Ok(ids.Where(names.ContainsKey).Select(i => new ContactDto(i, names[i])).OrderBy(c => c.Name));
    }

    [HttpPost("direct")]
    public async Task<IActionResult> Direct(DirectRequest r, CancellationToken ct)
    {
        var result = await service.OpenDirectAsync(r.UserId, ct);
        return result.IsSuccess ? Ok(new { id = result.Value }) : result.Error.ToProblem();
    }

    [HttpPost("groups")]
    public async Task<IActionResult> CreateGroup(GroupRequest r, CancellationToken ct)
    {
        var result = await service.CreateGroupAsync(r.Title, r.MemberIds ?? [], ct);
        return result.IsSuccess ? Created($"/api/v1/conversations/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
    }

    /// <summary>The team's group (its players and coach); calling it again adds the players who arrived since.</summary>
    [HttpPost("team/{teamId:guid}")]
    public async Task<IActionResult> TeamGroup(Guid teamId, CancellationToken ct)
    {
        var result = await service.SyncTeamGroupAsync(teamId, ct);
        return result.IsSuccess ? Ok(new { id = result.Value }) : result.Error.ToProblem();
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Rename(Guid id, TitleRequest r, CancellationToken ct) => Done(await service.RenameAsync(id, r.Title, ct));

    [HttpPost("{id:guid}/members")]
    public async Task<IActionResult> AddMembers(Guid id, MembersRequest r, CancellationToken ct) => Done(await service.AddMembersAsync(id, r.UserIds ?? [], ct));

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId, CancellationToken ct) => Done(await service.RemoveMemberAsync(id, userId, ct));

    [HttpPost("{id:guid}/leave")]
    public async Task<IActionResult> Leave(Guid id, CancellationToken ct) => Done(await service.RemoveMemberAsync(id, user.UserId, ct));

    [HttpPut("{id:guid}/mute")]
    public async Task<IActionResult> Mute(Guid id, MuteRequest r, CancellationToken ct) => Done(await service.SetMutedAsync(id, r.Muted, ct));

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct) => Done(await service.MarkReadAsync(id, ct));

    /// <summary>Newest first. Page back with <c>beforeUtc</c> (the oldest message you have), catch up with <c>afterUtc</c>.</summary>
    [HttpQuery("{id:guid}/messages")]
    public async Task<IActionResult> Messages(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] MessagesQuery? query, CancellationToken ct)
    {
        query ??= new(null, null, null);
        if (!await db.Participants.AnyAsync(p => p.ConversationId == id && p.UserId == user.UserId && p.LeftAtUtc == null, ct))
            return MessagingErrors.NotAMember.ToProblem();

        var q = MessageViews.MessageQuery(db.Messages.AsNoTracking()).Where(m => m.ConversationId == id);
        if (Dates.ToUtc(query.BeforeUtc) is { } before) q = q.Where(m => m.CreatedAtUtc < before);
        if (Dates.ToUtc(query.AfterUtc) is { } after) q = q.Where(m => m.CreatedAtUtc > after);
        var page = await q.OrderByDescending(m => m.CreatedAtUtc).Take(Paging.Take(query.Take, 50, 200)).ToListAsync(ct);
        return Ok(await views.ToDtosAsync(page, ct));
    }

    private async Task<IReadOnlyList<ConversationDto>> ToDtosAsync(IReadOnlyList<Conversation> conversations, CancellationToken ct)
    {
        var ids = conversations.Select(c => c.Id).ToList();
        var unread = await db.Messages.AsNoTracking()
            .Where(m => ids.Contains(m.ConversationId) && m.SenderUserId != user.UserId && m.DeletedAtUtc == null)
            .Join(db.Participants.Where(p => p.UserId == user.UserId), m => m.ConversationId, p => p.ConversationId,
                (m, p) => new { m.ConversationId, m.CreatedAtUtc, p.LastReadAtUtc })
            .Where(x => x.LastReadAtUtc == null || x.CreatedAtUtc > x.LastReadAtUtc)
            .GroupBy(x => x.ConversationId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        // A direct chat is titled with the other person's name.
        var others = conversations.Where(c => c.Kind == ConversationKind.Direct)
            .ToDictionary(c => c.Id, c => c.Participants.First(p => p.UserId != user.UserId).UserId);
        var names = await identity.GetUserNamesAsync(others.Values, ct);

        return conversations.Select(c =>
        {
            var me = c.Participants.Single(p => p.UserId == user.UserId);
            Guid? other = others.TryGetValue(c.Id, out var o) ? o : null;
            return new ConversationDto(c.Id, c.Kind.ToString(), other is { } u ? names.GetValueOrDefault(u, "?") : c.Title ?? "", c.TeamId, other,
                c.Participants.Count(p => p.LeftAtUtc == null), c.LastMessagePreview, c.LastMessageSenderId, c.LastMessageAtUtc,
                unread.GetValueOrDefault(c.Id), me.IsMuted, me.IsAdmin);
        }).ToList();
    }

    private IActionResult Done(Result r) => r.IsSuccess ? NoContent() : r.Error.ToProblem();
}

/// <summary>Messages of a conversation and what can be done to a message: edit, delete, react, vote.</summary>
[Authorize]
[Tags("Messaging")]
internal sealed class MessagesController(MessageService service) : ApiControllerBase
{
    [HttpPost(ApiRoutes.V1 + "/conversations/{conversationId:guid}/messages")]
    public async Task<IActionResult> Send(Guid conversationId, TextRequest r, CancellationToken ct)
    {
        var result = await service.SendTextAsync(conversationId, r.Body, r.ReplyToId, ct);
        return result.IsSuccess ? Created($"/api/v1/messages/{result.Value.Id}", result.Value) : result.Error.ToProblem();
    }

    [HttpPost(ApiRoutes.V1 + "/conversations/{conversationId:guid}/polls")]
    public async Task<IActionResult> SendPoll(Guid conversationId, PollRequest r, CancellationToken ct)
    {
        var result = await service.SendPollAsync(conversationId, r, ct);
        return result.IsSuccess ? Created($"/api/v1/messages/{result.Value.Id}", result.Value) : result.Error.ToProblem();
    }

    [HttpPut(ApiRoutes.V1 + "/messages/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, EditRequest r, CancellationToken ct) => Done(await service.EditAsync(id, r.Body, ct));

    [HttpDelete(ApiRoutes.V1 + "/messages/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => Done(await service.DeleteAsync(id, ct));

    [HttpPut(ApiRoutes.V1 + "/messages/{id:guid}/reaction")]
    public async Task<IActionResult> React(Guid id, ReactionRequest r, CancellationToken ct) => Done(await service.ReactAsync(id, r.Emoji, ct));

    [HttpDelete(ApiRoutes.V1 + "/messages/{id:guid}/reaction")]
    public async Task<IActionResult> RemoveReaction(Guid id, CancellationToken ct) => Done(await service.RemoveReactionAsync(id, ct));

    /// <summary>Replaces my answer(s); an empty list withdraws my vote.</summary>
    [HttpPut(ApiRoutes.V1 + "/messages/{id:guid}/votes")]
    public async Task<IActionResult> Vote(Guid id, VoteRequest r, CancellationToken ct) => Done(await service.VoteAsync(id, r.OptionIds ?? [], ct));

    [HttpPost(ApiRoutes.V1 + "/messages/{id:guid}/close-poll")]
    public async Task<IActionResult> ClosePoll(Guid id, CancellationToken ct) => Done(await service.ClosePollAsync(id, ct));

    private IActionResult Done(Result r) => r.IsSuccess ? NoContent() : r.Error.ToProblem();
}
