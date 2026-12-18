using Bob1.Shared.Contracts.Identity;

namespace Bob1.Modules.Messaging.Application;

internal sealed record ReactionDto(string Emoji, IReadOnlyList<Guid> UserIds);
internal sealed record LinkPreviewDto(string Url, string? Title, string? Description, string? ImageUrl, string? SiteName);
/// <summary>VoterIds is empty for an anonymous poll: only the count is known.</summary>
internal sealed record PollOptionDto(Guid Id, string Text, int VoteCount, IReadOnlyList<Guid> VoterIds);

/// <summary>MyOptionIds is the viewer's own answer (empty in a broadcast: each recipient gets their own copy).</summary>
internal sealed record PollDto(string Question, bool AllowMultiple, bool IsAnonymous, DateTime? ClosesAtUtc, bool IsClosed, int TotalVoters,
    IReadOnlyList<PollOptionDto> Options, IReadOnlyList<Guid> MyOptionIds);
internal sealed record ReplyDto(Guid Id, Guid SenderUserId, string? Body, bool IsDeleted);
/// <summary>Open a picture or video at /api/v1/media/{MediaId}.</summary>
internal sealed record AttachmentDto(Guid MediaId, string Kind, string ContentType, string FileName, long SizeBytes);

/// <summary>
/// One payload serves the whole conversation (reactions carry the user ids); only a poll differs per viewer (their own
/// answer), and an anonymous poll never carries who voted.
/// </summary>
internal sealed record MessageDto(
    Guid Id, Guid ConversationId, Guid SenderUserId, string SenderName, Guid? SenderAvatarMediaId, string Kind, string? Body, Guid? ReplyToId, ReplyDto? ReplyTo,
    DateTime CreatedAtUtc, DateTime? EditedAtUtc, bool IsDeleted, bool IsForwarded, LinkPreviewDto? Preview,
    IReadOnlyList<AttachmentDto> Attachments, IReadOnlyList<ReactionDto> Reactions, PollDto? Poll);

internal sealed class MessageViews(MessagingDbContext db, IIdentityApi identity, TimeProvider clock)
{
    /// <summary>Loads a message with everything its view needs.</summary>
    public Task<Message?> LoadAsync(Guid id, CancellationToken ct) =>
        MessageQuery(db.Messages).SingleOrDefaultAsync(m => m.Id == id, ct);

    public static IQueryable<Message> MessageQuery(IQueryable<Message> q) =>
        q.Include(m => m.Reactions).Include(m => m.Attachments).Include(m => m.Preview).Include(m => m.Poll).ThenInclude(p => p!.Options)
            .Include(m => m.Poll).ThenInclude(p => p!.Votes).AsSplitQuery();

    public async Task<IReadOnlyList<MessageDto>> ToDtosAsync(IReadOnlyCollection<Message> messages, Guid? viewerId, CancellationToken ct)
    {
        if (messages.Count == 0) return [];
        var now = clock.GetUtcNow().UtcDateTime;
        var senders = messages.Select(m => m.SenderUserId).Distinct().ToList();
        var names = await identity.GetUserNamesAsync(senders, ct);
        var avatars = await identity.GetAvatarMediaIdsAsync(senders, ct);

        var replyIds = messages.Where(m => m.ReplyToId is not null).Select(m => m.ReplyToId!.Value).Distinct().ToList();
        var replies = replyIds.Count == 0
            ? new Dictionary<Guid, ReplyDto>()
            : await db.Messages.AsNoTracking().Where(m => replyIds.Contains(m.Id))
                .Select(m => new ReplyDto(m.Id, m.SenderUserId, m.Body, m.DeletedAtUtc != null)).ToDictionaryAsync(r => r.Id, ct);

        return messages.Select(m => new MessageDto(
            m.Id, m.ConversationId, m.SenderUserId, names.GetValueOrDefault(m.SenderUserId, "?"),
            avatars.TryGetValue(m.SenderUserId, out var avatar) ? avatar : null, m.Kind.ToString(), m.Body,
            m.ReplyToId, m.ReplyToId is { } r ? replies.GetValueOrDefault(r) : null,
            m.CreatedAtUtc, m.EditedAtUtc, m.IsDeleted, m.IsForwarded,
            m.Preview is { } p ? new LinkPreviewDto(p.Url, p.Title, p.Description, p.ImageUrl, p.SiteName) : null,
            m.Attachments.OrderBy(a => a.Position).Select(a => new AttachmentDto(a.MediaId, a.Kind, a.ContentType, a.FileName, a.SizeBytes)).ToList(),
            m.Reactions.GroupBy(x => x.Emoji).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                .Select(g => new ReactionDto(g.Key, g.Select(x => x.UserId).ToList())).ToList(),
            m.Poll is { } poll && !m.IsDeleted
                ? new PollDto(poll.Question, poll.AllowMultiple, poll.IsAnonymous, poll.ClosesAtUtc, !poll.IsOpen(now),
                    poll.Votes.Select(v => v.UserId).Distinct().Count(),
                    poll.Options.OrderBy(o => o.Position)
                        .Select(o => new PollOptionDto(o.Id, o.Text, poll.Votes.Count(v => v.OptionId == o.Id),
                            poll.IsAnonymous ? [] : poll.Votes.Where(v => v.OptionId == o.Id).Select(v => v.UserId).ToList())).ToList(),
                    viewerId is { } me ? poll.Votes.Where(v => v.UserId == me).Select(v => v.OptionId).ToList() : [])
                : null)).ToList();
    }

    public async Task<MessageDto> ToDtoAsync(Message message, Guid? viewerId, CancellationToken ct) => (await ToDtosAsync([message], viewerId, ct))[0];
}
