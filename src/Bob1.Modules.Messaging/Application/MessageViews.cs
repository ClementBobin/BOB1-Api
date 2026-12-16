using Bob1.Shared.Contracts.Identity;

namespace Bob1.Modules.Messaging.Application;

internal sealed record ReactionDto(string Emoji, IReadOnlyList<Guid> UserIds);
internal sealed record LinkPreviewDto(string Url, string? Title, string? Description, string? ImageUrl, string? SiteName);
internal sealed record PollOptionDto(Guid Id, string Text, IReadOnlyList<Guid> VoterIds);
internal sealed record PollDto(string Question, bool AllowMultiple, DateTime? ClosesAtUtc, bool IsClosed, IReadOnlyList<PollOptionDto> Options);
internal sealed record ReplyDto(Guid Id, Guid SenderUserId, string? Body, bool IsDeleted);

/// <summary>
/// The same payload goes to everybody (REST and real-time): reactions and votes carry the user ids, so a client derives
/// "my reaction / my vote" itself and one broadcast serves the whole conversation.
/// </summary>
internal sealed record MessageDto(
    Guid Id, Guid ConversationId, Guid SenderUserId, string SenderName, string Kind, string? Body, Guid? ReplyToId, ReplyDto? ReplyTo,
    DateTime CreatedAtUtc, DateTime? EditedAtUtc, bool IsDeleted, LinkPreviewDto? Preview,
    IReadOnlyList<ReactionDto> Reactions, PollDto? Poll);

internal sealed class MessageViews(MessagingDbContext db, IIdentityApi identity, TimeProvider clock)
{
    /// <summary>Loads a message with everything its view needs.</summary>
    public Task<Message?> LoadAsync(Guid id, CancellationToken ct) =>
        MessageQuery(db.Messages).SingleOrDefaultAsync(m => m.Id == id, ct);

    public static IQueryable<Message> MessageQuery(IQueryable<Message> q) =>
        q.Include(m => m.Reactions).Include(m => m.Preview).Include(m => m.Poll).ThenInclude(p => p!.Options)
            .Include(m => m.Poll).ThenInclude(p => p!.Votes).AsSplitQuery();

    public async Task<IReadOnlyList<MessageDto>> ToDtosAsync(IReadOnlyCollection<Message> messages, CancellationToken ct)
    {
        if (messages.Count == 0) return [];
        var now = clock.GetUtcNow().UtcDateTime;
        var names = await identity.GetUserNamesAsync(messages.Select(m => m.SenderUserId), ct);

        var replyIds = messages.Where(m => m.ReplyToId is not null).Select(m => m.ReplyToId!.Value).Distinct().ToList();
        var replies = replyIds.Count == 0
            ? new Dictionary<Guid, ReplyDto>()
            : await db.Messages.AsNoTracking().Where(m => replyIds.Contains(m.Id))
                .Select(m => new ReplyDto(m.Id, m.SenderUserId, m.Body, m.DeletedAtUtc != null)).ToDictionaryAsync(r => r.Id, ct);

        return messages.Select(m => new MessageDto(
            m.Id, m.ConversationId, m.SenderUserId, names.GetValueOrDefault(m.SenderUserId, "?"), m.Kind.ToString(), m.Body,
            m.ReplyToId, m.ReplyToId is { } r ? replies.GetValueOrDefault(r) : null,
            m.CreatedAtUtc, m.EditedAtUtc, m.IsDeleted,
            m.Preview is { } p ? new LinkPreviewDto(p.Url, p.Title, p.Description, p.ImageUrl, p.SiteName) : null,
            m.Reactions.GroupBy(x => x.Emoji).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                .Select(g => new ReactionDto(g.Key, g.Select(x => x.UserId).ToList())).ToList(),
            m.Poll is { } poll && !m.IsDeleted
                ? new PollDto(poll.Question, poll.AllowMultiple, poll.ClosesAtUtc, !poll.IsOpen(now),
                    poll.Options.OrderBy(o => o.Position)
                        .Select(o => new PollOptionDto(o.Id, o.Text, poll.Votes.Where(v => v.OptionId == o.Id).Select(v => v.UserId).ToList())).ToList())
                : null)).ToList();
    }

    public async Task<MessageDto> ToDtoAsync(Message message, CancellationToken ct) => (await ToDtosAsync([message], ct))[0];
}
