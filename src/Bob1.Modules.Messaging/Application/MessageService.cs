using Bob1.Shared.Contracts.Identity;
using Bob1.Shared.Contracts.Notifications;

namespace Bob1.Modules.Messaging.Application;

internal sealed record PollRequest(string Question, string[] Options, bool AllowMultiple, DateTime? ClosesAtUtc);

internal sealed class MessageService(
    MessagingDbContext db, MessageViews views, ChatPublisher publisher, PreviewQueue previews, INotificationsApi notifications,
    IIdentityApi identity, ICurrentUser user, TimeProvider clock, ILogger<MessageService> log)
{
    private static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(15);

    public async Task<Result<MessageDto>> SendTextAsync(Guid conversationId, string? body, Guid? replyToId, CancellationToken ct)
    {
        if (Guard.NotBlank(body, "body", 4000) is { } invalid) return invalid;
        var conv = await LoadConversationAsync(conversationId, ct);
        if (conv is null) return MessagingErrors.NotAMember;
        if (replyToId is { } r && !await db.Messages.AnyAsync(m => m.Id == r && m.ConversationId == conversationId, ct))
            return MessagingErrors.MessageNotFound;

        var now = clock.GetUtcNow().UtcDateTime;
        var message = Message.Text(conversationId, user.UserId, body!.Trim(), replyToId, now);
        db.Messages.Add(message);
        conv.Touch(message.Body!, user.UserId, now);
        await db.SaveChangesAsync(ct);

        if (LinkPreviewFetcher.FirstUrl(message.Body) is { } url) previews.Enqueue(message.Id, url);
        return await DeliverAsync(conv, message, ct);
    }

    public async Task<Result<MessageDto>> SendPollAsync(Guid conversationId, PollRequest r, CancellationToken ct)
    {
        var options = (r.Options ?? []).Select(o => o?.Trim() ?? "").Where(o => o.Length > 0).ToList();
        if (Guard.NotBlank(r.Question, "question", 300) is { } invalid) return invalid;
        if (options.Count is < 2 or > 10) return Error.Validation("poll.options", "A poll needs between 2 and 10 options.");
        if (options.Any(o => o.Length > 100)) return Error.Validation("poll.option_too_long", "An option must be at most 100 characters.");
        if (options.Select(o => o.ToLowerInvariant()).Distinct().Count() != options.Count) return Error.Validation("poll.duplicate", "Options must be different.");
        var now = clock.GetUtcNow().UtcDateTime;
        var closes = Dates.ToUtc(r.ClosesAtUtc);
        if (closes is { } c && c <= now) return Error.Validation("poll.closes_in_past", "The closing date must be in the future.");

        var conv = await LoadConversationAsync(conversationId, ct);
        if (conv is null) return MessagingErrors.NotAMember;

        var message = Message.CreatePoll(conversationId, user.UserId, r.Question.Trim(), options, r.AllowMultiple, closes, now);
        db.Messages.Add(message);
        conv.Touch("📊 " + message.Body, user.UserId, now);
        await db.SaveChangesAsync(ct);
        return await DeliverAsync(conv, message, ct);
    }

    public async Task<Result> EditAsync(Guid messageId, string? body, CancellationToken ct)
    {
        if (Guard.NotBlank(body, "body", 4000) is { } invalid) return invalid;
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        if (message!.SenderUserId != user.UserId) return MessagingErrors.NotYourMessage;
        var now = clock.GetUtcNow().UtcDateTime;
        if (now - message.CreatedAtUtc > EditWindow) return MessagingErrors.EditWindowPassed;

        var edited = message.Edit(body!.Trim(), now);
        if (!edited.IsSuccess) return edited;
        await db.SaveChangesAsync(ct);

        if (LinkPreviewFetcher.FirstUrl(message.Body) is { } url) previews.Enqueue(message.Id, url);
        await PublishAsync(conv!, message, ct);
        return Result.Success();
    }

    /// <summary>The author, or an admin of the group, deletes: the content is erased, the placeholder stays in the thread.</summary>
    public async Task<Result> DeleteAsync(Guid messageId, CancellationToken ct)
    {
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        var me = conv!.Active(user.UserId)!;
        if (message!.SenderUserId != user.UserId && !(conv.Kind == ConversationKind.Group && me.IsAdmin)) return MessagingErrors.NotYourMessage;
        if (message.IsDeleted) return Result.Success();

        message.Delete(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await PublishAsync(conv, message, ct);
        return Result.Success();
    }

    /// <summary>Sets my reaction (a different emoji replaces it, the same one removes it).</summary>
    public async Task<Result> ReactAsync(Guid messageId, string? emoji, CancellationToken ct)
    {
        emoji = emoji?.Trim();
        if (string.IsNullOrEmpty(emoji) || emoji.Length > 16) return Error.Validation("emoji.invalid", "'emoji' must be one emoji (16 characters at most).");
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;

        var reacted = message!.React(user.UserId, emoji, clock.GetUtcNow().UtcDateTime);
        if (!reacted.IsSuccess) return reacted;
        await db.SaveChangesAsync(ct);
        await PublishAsync(conv!, message, ct);
        return Result.Success();
    }

    public async Task<Result> RemoveReactionAsync(Guid messageId, CancellationToken ct)
    {
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        message!.RemoveReaction(user.UserId);
        await db.SaveChangesAsync(ct);
        await PublishAsync(conv!, message, ct);
        return Result.Success();
    }

    public async Task<Result> VoteAsync(Guid messageId, IReadOnlyCollection<Guid>? optionIds, CancellationToken ct)
    {
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        if (message!.Poll is null || message.IsDeleted) return MessagingErrors.NotAPoll;

        var voted = message.Poll.Vote(user.UserId, optionIds ?? [], clock.GetUtcNow().UtcDateTime);
        if (!voted.IsSuccess) return voted;
        await db.SaveChangesAsync(ct);
        await PublishAsync(conv!, message, ct);
        return Result.Success();
    }

    public async Task<Result> ClosePollAsync(Guid messageId, CancellationToken ct)
    {
        var (message, conv, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        if (message!.Poll is null || message.IsDeleted) return MessagingErrors.NotAPoll;
        var me = conv!.Active(user.UserId)!;
        if (message.SenderUserId != user.UserId && !(conv.Kind == ConversationKind.Group && me.IsAdmin)) return MessagingErrors.NotYourMessage;

        message.Poll.Close();
        await db.SaveChangesAsync(ct);
        await PublishAsync(conv, message, ct);
        return Result.Success();
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    /// <summary>The conversation with its participants, or null when I am not an active member.</summary>
    private async Task<Conversation?> LoadConversationAsync(Guid id, CancellationToken ct)
    {
        var conv = await db.Conversations.Include(c => c.Participants).SingleOrDefaultAsync(c => c.Id == id, ct);
        return conv?.Active(user.UserId) is null ? null : conv;
    }

    private async Task<(Message? Message, Conversation? Conv, Error? Error)> LoadMessageAsync(Guid id, CancellationToken ct)
    {
        var message = await views.LoadAsync(id, ct);
        if (message is null) return (null, null, MessagingErrors.MessageNotFound);
        var conv = await LoadConversationAsync(message.ConversationId, ct);
        return conv is null ? (null, null, MessagingErrors.NotAMember) : (message, conv, null);
    }

    /// <summary>A new message: real-time to every member's devices (mine included), push to the others unless muted.</summary>
    private async Task<MessageDto> DeliverAsync(Conversation conv, Message message, CancellationToken ct)
    {
        var dto = await views.ToDtoAsync(message, ct);
        await publisher.PublishAsync(conv.ActiveUserIds, "message", dto, ct);

        await Safe.RunAsync(log, "chat push", async () =>
        {
            var recipients = conv.Participants.Where(p => p.LeftAtUtc is null && p.UserId != user.UserId && !p.IsMuted).Select(p => p.UserId).ToList();
            if (recipients.Count == 0) return;
            var text = message.Kind == MessageKind.Poll ? "📊 Sondage : " + message.Body : message.Body!;
            text = text.Length > 100 ? text[..100] + "…" : text;
            var sender = dto.SenderName;
            await notifications.SendPushAsync(recipients, conv.Kind == ConversationKind.Group ? conv.Title! : sender,
                conv.Kind == ConversationKind.Group ? $"{sender} : {text}" : text,
                new Dictionary<string, string> { ["type"] = "chat_message", ["conversationId"] = conv.Id.ToString(), ["messageId"] = message.Id.ToString() }, ct);
        });
        return dto;
    }

    /// <summary>A change to an existing message (edit, delete, reaction, vote): real-time only, no push.</summary>
    private async Task PublishAsync(Conversation conv, Message message, CancellationToken ct) =>
        await publisher.PublishAsync(conv.ActiveUserIds, "message", await views.ToDtoAsync(message, ct), ct);
}
