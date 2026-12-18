using Bob1.Shared.Contracts.Identity;
using Bob1.Shared.Contracts.Media;
using Bob1.Shared.Contracts.Notifications;

namespace Bob1.Modules.Messaging.Application;

internal sealed record PollRequest(string Question, string[] Options, bool AllowMultiple, bool Anonymous, DateTime? ClosesAtUtc);

internal sealed class MessageService(
    MessagingDbContext db, MessageViews views, ChatPublisher publisher, PreviewQueue previews, INotificationsApi notifications,
    IIdentityApi identity, IMediaApi media, ConversationService conversations, ICurrentUser user, TimeProvider clock, ILogger<MessageService> log)
{
    private static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(15);

    private const int MaxAttachments = 10;

    /// <summary>Words, pictures, GIFs, videos, files or any mix: at least a body or one attachment (uploaded first, POST /media).</summary>
    public async Task<Result<MessageDto>> SendTextAsync(Guid conversationId, string? body, Guid? replyToId, IReadOnlyCollection<Guid>? attachmentIds, CancellationToken ct)
    {
        var ids = (attachmentIds ?? []).Distinct().ToList();
        if (string.IsNullOrWhiteSpace(body) && ids.Count == 0) return Error.Validation("message.empty", "A message needs words or an attachment.");
        if (!string.IsNullOrWhiteSpace(body) && body.Length > 4000) return Error.Validation("body.too_long", "'body' must be at most 4000 characters.");
        if (ids.Count > MaxAttachments) return Error.Validation("attachments.too_many", $"A message carries at most {MaxAttachments} attachments.");

        var attachments = new List<AttachmentInfo>();
        if (ids.Count > 0)
        {
            var found = await media.GetInfoAsync(ids, ct);
            foreach (var id in ids)
            {
                if (!found.TryGetValue(id, out var f) || f.OwnerUserId != user.UserId)
                    return Error.Validation("attachment.invalid", "An attachment is unknown or was uploaded by somebody else.");
                attachments.Add(new AttachmentInfo(f.Id, f.Kind, f.ContentType, f.FileName, f.SizeBytes));
            }
        }

        var conv = await LoadConversationAsync(conversationId, ct);
        if (conv is null) return MessagingErrors.NotAMember;
        if (replyToId is { } r && !await db.Messages.AnyAsync(m => m.Id == r && m.ConversationId == conversationId, ct))
            return MessagingErrors.MessageNotFound;

        var now = clock.GetUtcNow().UtcDateTime;
        var message = Message.Text(conversationId, user.UserId, body?.Trim(), replyToId, now, attachments);
        db.Messages.Add(message);
        conv.Touch(message.PreviewText(), user.UserId, now);
        await db.SaveChangesAsync(ct);

        if (LinkPreviewFetcher.FirstUrl(message.Body) is { } url) previews.Enqueue(message.Id, url);
        return await DeliverAsync(conv, message, ct);
    }

    private const int MaxForwardTargets = 10;

    /// <summary>
    /// Sends a copy of a message (words, pictures, files…) to conversations I belong to and/or to people (a direct chat is opened if needed).
    /// The copy is mine and says "forwarded"; the attachments are shared, not duplicated. Returns how many conversations received it.
    /// </summary>
    public async Task<Result<int>> ForwardAsync(Guid messageId, IReadOnlyCollection<Guid>? conversationIds, IReadOnlyCollection<Guid>? userIds, CancellationToken ct)
    {
        var targets = (conversationIds ?? []).Distinct().ToList();
        var people = (userIds ?? []).Distinct().ToList();
        if (targets.Count + people.Count == 0) return Error.Validation("forward.no_target", "Pick at least one conversation or person.");
        if (targets.Count + people.Count > MaxForwardTargets) return Error.Validation("forward.too_many", $"A message can be forwarded to {MaxForwardTargets} destinations at most.");

        var (source, _, error) = await LoadMessageAsync(messageId, ct);
        if (error is not null) return error;
        if (source!.IsDeleted) return MessagingErrors.MessageDeleted;
        if (source.Kind == MessageKind.Poll) return MessagingErrors.NotForwardable;

        foreach (var userId in people)
        {
            var opened = await conversations.OpenDirectAsync(userId, ct);
            if (!opened.IsSuccess) return opened.Error;
            if (!targets.Contains(opened.Value)) targets.Add(opened.Value);
        }

        // Everything is checked before anything is sent: I must belong to each destination.
        var destinations = new List<Conversation>();
        foreach (var id in targets)
        {
            var conv = await LoadConversationAsync(id, ct);
            if (conv is null) return MessagingErrors.NotAMember;
            destinations.Add(conv);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var files = source.Attachments.OrderBy(a => a.Position)
            .Select(a => new AttachmentInfo(a.MediaId, a.Kind, a.ContentType, a.FileName, a.SizeBytes)).ToList();
        var copies = new List<(Conversation Conv, Message Copy)>();
        foreach (var conv in destinations)
        {
            var copy = Message.Text(conv.Id, user.UserId, source.Body, null, now, files, forwarded: true);
            db.Messages.Add(copy);
            conv.Touch(copy.PreviewText(), user.UserId, now);
            copies.Add((conv, copy));
        }
        await db.SaveChangesAsync(ct);

        foreach (var (conv, copy) in copies)
        {
            if (LinkPreviewFetcher.FirstUrl(copy.Body) is { } url) previews.Enqueue(copy.Id, url);
            await DeliverAsync(conv, copy, ct);
        }
        return copies.Count;
    }

    public async Task<Result<MessageDto>> SendPollAsync(Guid conversationId, PollRequest r, CancellationToken ct)
    {
        var options = (r.Options ?? []).Select(o => o?.Trim() ?? "").Where(o => o.Length > 0).ToList();
        if (Guard.NotBlank(r.Question, "question", 300) is { } invalid) return invalid;
        if (options.Count < 2) return Error.Validation("poll.options", "A poll needs at least 2 options.");
        if (options.Any(o => o.Length > 100)) return Error.Validation("poll.option_too_long", "An option must be at most 100 characters.");
        if (options.Select(o => o.ToLowerInvariant()).Distinct().Count() != options.Count) return Error.Validation("poll.duplicate", "Options must be different.");
        var now = clock.GetUtcNow().UtcDateTime;
        var closes = Dates.ToUtc(r.ClosesAtUtc);
        if (closes is { } c && c <= now) return Error.Validation("poll.closes_in_past", "The closing date must be in the future.");

        var conv = await LoadConversationAsync(conversationId, ct);
        if (conv is null) return MessagingErrors.NotAMember;

        var message = Message.CreatePoll(conversationId, user.UserId, r.Question.Trim(), options, r.AllowMultiple, r.Anonymous, closes, now);
        db.Messages.Add(message);
        conv.Touch(message.PreviewText(), user.UserId, now);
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

        var files = message.Attachments.Select(a => a.MediaId).ToList();
        message.Delete(clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        if (files.Count > 0)
            await Safe.RunAsync(log, "delete attachments", async () =>
            {
                // A forwarded copy shares the file: only a file no other message uses is deleted.
                var shared = await db.Attachments.AsNoTracking().Where(a => files.Contains(a.MediaId)).Select(a => a.MediaId).Distinct().ToListAsync(ct);
                var unused = files.Except(shared).ToList();
                if (unused.Count > 0) await media.DeleteAsync(unused, ct);   // free the space
            });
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
        var dto = await views.ToDtoAsync(message, user.UserId, ct);
        await BroadcastAsync(conv, message, ct);

        await Safe.RunAsync(log, "chat push", async () =>
        {
            var recipients = conv.Participants.Where(p => p.LeftAtUtc is null && p.UserId != user.UserId && !p.IsMuted).Select(p => p.UserId).ToList();
            if (recipients.Count == 0) return;
            var text = message.Kind == MessageKind.Poll ? "📊 Sondage : " + message.Body : message.PreviewText();
            text = text.Length > 100 ? text[..100] + "…" : text;
            var sender = dto.SenderName;
            await notifications.SendPushAsync(recipients, conv.Kind == ConversationKind.Group ? conv.Title! : sender,
                conv.Kind == ConversationKind.Group ? $"{sender} : {text}" : text,
                new Dictionary<string, string> { ["type"] = "chat_message", ["conversationId"] = conv.Id.ToString(), ["messageId"] = message.Id.ToString() }, ct);
        });
        return dto;
    }

    /// <summary>A change to an existing message (edit, delete, reaction, vote): real-time only, no push.</summary>
    private async Task PublishAsync(Conversation conv, Message message, CancellationToken ct) => await BroadcastAsync(conv, message, ct);

    /// <summary>One copy for everybody; a poll goes out once per member, each with only that member's own answer.</summary>
    private async Task BroadcastAsync(Conversation conv, Message message, CancellationToken ct)
    {
        var dto = await views.ToDtoAsync(message, null, ct);
        if (dto.Poll is null || message.Poll is null)
        {
            await publisher.PublishAsync(conv.ActiveUserIds, "message", dto, ct);
            return;
        }
        foreach (var userId in conv.ActiveUserIds)
        {
            var mine = message.Poll.Votes.Where(v => v.UserId == userId).Select(v => v.OptionId).ToList();
            await publisher.PublishAsync([userId], "message", dto with { Poll = dto.Poll with { MyOptionIds = mine } }, ct);
        }
    }
}
