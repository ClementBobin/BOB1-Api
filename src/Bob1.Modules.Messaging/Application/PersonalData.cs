using Bob1.Shared.Contracts.Privacy;

namespace Bob1.Modules.Messaging.Application;

internal sealed class MessagingPersonalData(MessagingDbContext db) : IPersonalDataContributor
{
    public string Section => "messaging";

    public async Task<object> ExportAsync(PersonalDataSubject s, CancellationToken ct)
    {
        var messages = await db.Messages.AsNoTracking().Where(m => m.SenderUserId == s.UserId && m.DeletedAtUtc == null)
            .OrderBy(m => m.CreatedAtUtc).Select(m => new { m.ConversationId, m.Kind, m.Body, m.CreatedAtUtc, m.EditedAtUtc }).ToListAsync(ct);
        var conversations = await db.Participants.AsNoTracking().Where(p => p.UserId == s.UserId)
            .Select(p => new { p.ConversationId, p.JoinedAtUtc, p.LeftAtUtc }).ToListAsync(ct);
        var reactions = await db.Reactions.AsNoTracking().Where(r => r.UserId == s.UserId).Select(r => new { r.MessageId, r.Emoji, r.CreatedAtUtc }).ToListAsync(ct);
        var votes = await db.PollVotes.AsNoTracking().Where(v => v.UserId == s.UserId).Select(v => new { v.PollMessageId, v.OptionId, v.CreatedAtUtc }).ToListAsync(ct);
        return new { messages, conversations, reactions, pollVotes = votes };
    }

    public async Task EraseAsync(PersonalDataSubject s, CancellationToken ct)
    {
        // Other people's conversations keep their thread: the person's messages become "deleted" placeholders by nobody.
        var now = DateTime.UtcNow;
        await db.Messages.Where(m => m.SenderUserId == s.UserId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Body, (string?)null).SetProperty(m => m.DeletedAtUtc, now).SetProperty(m => m.SenderUserId, Guid.Empty), ct);
        await db.Reactions.Where(r => r.UserId == s.UserId).ExecuteDeleteAsync(ct);
        await db.PollVotes.Where(v => v.UserId == s.UserId).ExecuteDeleteAsync(ct);
        await db.Participants.Where(p => p.UserId == s.UserId && p.LeftAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.LeftAtUtc, now), ct);
    }
}
