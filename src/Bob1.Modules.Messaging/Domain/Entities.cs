namespace Bob1.Modules.Messaging.Domain;

internal enum ConversationKind { Direct, Group }
internal enum MessageKind { Text, Poll }

internal sealed class Conversation
{
    private readonly List<Participant> _participants = [];

    public Guid Id { get; private set; } = Guid.NewGuid();
    public ConversationKind Kind { get; private set; }
    public string? Title { get; private set; }
    /// <summary>Set for the automatic group of a team (one per team).</summary>
    public Guid? TeamId { get; private set; }
    /// <summary>"smallerId:biggerId" for a direct chat: unique, so two people only ever have one.</summary>
    public string? DirectKey { get; private set; }
    /// <summary>The group's picture (a file of the Media module); null = the app shows an icon. Groups only.</summary>
    public Guid? PictureMediaId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? LastMessageAtUtc { get; private set; }
    public string? LastMessagePreview { get; private set; }
    public Guid? LastMessageSenderId { get; private set; }

    public IReadOnlyCollection<Participant> Participants => _participants;

    private Conversation() { }

    public static string KeyOf(Guid a, Guid b) => a.CompareTo(b) < 0 ? $"{a}:{b}" : $"{b}:{a}";

    public static Conversation CreateDirect(Guid a, Guid b, DateTime now)
    {
        var c = new Conversation { Kind = ConversationKind.Direct, DirectKey = KeyOf(a, b), CreatedByUserId = a, CreatedAtUtc = now };
        c._participants.Add(Participant.Create(c.Id, a, false, now));
        c._participants.Add(Participant.Create(c.Id, b, false, now));
        return c;
    }

    public static Conversation CreateGroup(string title, Guid? teamId, Guid creator, IEnumerable<Guid> members, DateTime now)
    {
        var c = new Conversation { Kind = ConversationKind.Group, Title = title, TeamId = teamId, CreatedByUserId = creator, CreatedAtUtc = now };
        c._participants.Add(Participant.Create(c.Id, creator, true, now));
        foreach (var m in members.Distinct().Where(m => m != creator)) c._participants.Add(Participant.Create(c.Id, m, false, now));
        return c;
    }

    public Participant? Active(Guid userId) => _participants.SingleOrDefault(p => p.UserId == userId && p.LeftAtUtc is null);
    public IEnumerable<Guid> ActiveUserIds => _participants.Where(p => p.LeftAtUtc is null).Select(p => p.UserId);

    public Result SetPicture(Guid? mediaId)
    {
        if (Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        PictureMediaId = mediaId;
        return Result.Success();
    }

    public Result Rename(string title)
    {
        if (Kind != ConversationKind.Group) return MessagingErrors.NotAGroup;
        Title = title;
        return Result.Success();
    }

    /// <summary>Adds the user (or brings back someone who left). Returns true when something changed.</summary>
    public bool AddMember(Guid userId, DateTime now)
    {
        var existing = _participants.SingleOrDefault(p => p.UserId == userId);
        if (existing is null) { _participants.Add(Participant.Create(Id, userId, false, now)); return true; }
        if (existing.LeftAtUtc is null) return false;
        existing.Rejoin(now);
        return true;
    }

    public bool RemoveMember(Guid userId, DateTime now)
    {
        var p = Active(userId);
        if (p is null) return false;
        p.Leave(now);
        // A group must keep an admin: the longest-standing member takes over.
        if (p.IsAdmin && !_participants.Any(x => x.LeftAtUtc is null && x.IsAdmin))
            _participants.Where(x => x.LeftAtUtc is null).OrderBy(x => x.JoinedAtUtc).FirstOrDefault()?.MakeAdmin();
        return true;
    }

    public void Touch(string preview, Guid senderId, DateTime now)
    {
        LastMessageAtUtc = now;
        LastMessagePreview = preview.Length > 120 ? preview[..120] : preview;
        LastMessageSenderId = senderId;
    }
}

internal sealed class Participant
{
    public Guid ConversationId { get; private set; }
    public Guid UserId { get; private set; }
    public bool IsAdmin { get; private set; }
    public DateTime JoinedAtUtc { get; private set; }
    public DateTime? LeftAtUtc { get; private set; }
    public DateTime? LastReadAtUtc { get; private set; }
    public bool IsMuted { get; private set; }

    private Participant() { }

    public static Participant Create(Guid conversationId, Guid userId, bool isAdmin, DateTime now) =>
        new() { ConversationId = conversationId, UserId = userId, IsAdmin = isAdmin, JoinedAtUtc = now };

    public void Leave(DateTime now) => LeftAtUtc = now;
    public void Rejoin(DateTime now) { LeftAtUtc = null; JoinedAtUtc = now; LastReadAtUtc = null; }
    public void MakeAdmin() => IsAdmin = true;
    public void MarkRead(DateTime now) => LastReadAtUtc = now;
    public void SetMuted(bool muted) => IsMuted = muted;
}

/// <summary>What a message carries once uploaded (the file itself lives in the Media module).</summary>
internal sealed record AttachmentInfo(Guid MediaId, string Kind, string ContentType, string FileName, long SizeBytes);

internal sealed class Message
{
    private readonly List<MessageReaction> _reactions = [];
    private readonly List<MessageAttachment> _attachments = [];

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ConversationId { get; private set; }
    public Guid SenderUserId { get; private set; }
    public MessageKind Kind { get; private set; }
    public string? Body { get; private set; }
    public Guid? ReplyToId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? EditedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    /// <summary>A copy of a message sent on by somebody else (shown as "forwarded"; the original author is not named).</summary>
    public bool IsForwarded { get; private set; }

    public IReadOnlyCollection<MessageReaction> Reactions => _reactions;
    public IReadOnlyCollection<MessageAttachment> Attachments => _attachments;
    public LinkPreview? Preview { get; private set; }
    public Poll? Poll { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    private Message() { }

    /// <summary>A text message: words, pictures, GIFs, videos, files, or any mix (a body or at least one attachment).</summary>
    public static Message Text(Guid conversationId, Guid sender, string? body, Guid? replyTo, DateTime now, IEnumerable<AttachmentInfo>? attachments = null, bool forwarded = false)
    {
        var m = new Message
        {
            ConversationId = conversationId, SenderUserId = sender, Kind = MessageKind.Text,
            Body = string.IsNullOrWhiteSpace(body) ? null : body, ReplyToId = replyTo, CreatedAtUtc = now, IsForwarded = forwarded
        };
        var position = 0;
        foreach (var a in attachments ?? []) m._attachments.Add(MessageAttachment.Create(m.Id, a, position++));
        return m;
    }

    /// <summary>The short text of the conversation list and of the push: the words, or what was sent.</summary>
    public string PreviewText()
    {
        if (Kind == MessageKind.Poll) return "📊 " + Body;
        if (!string.IsNullOrWhiteSpace(Body)) return Body;
        if (_attachments.Count == 0) return "";
        if (_attachments.Count > 1) return $"📎 {_attachments.Count} pièces jointes";
        var a = _attachments[0];
        return a.Kind switch
        {
            "Image" when a.ContentType == "image/gif" => "GIF",
            "Image" => "📷 Photo",
            "Video" => "🎥 Vidéo",
            _ => "📎 " + a.FileName
        };
    }

    public static Message CreatePoll(Guid conversationId, Guid sender, string question, IEnumerable<string> options, bool multiple, bool anonymous, DateTime? closesAt, DateTime now)
    {
        var m = new Message { ConversationId = conversationId, SenderUserId = sender, Kind = MessageKind.Poll, Body = question, CreatedAtUtc = now };
        m.Poll = Poll.Create(m.Id, question, options, multiple, anonymous, closesAt);
        return m;
    }

    public Result Edit(string body, DateTime now)
    {
        if (IsDeleted) return MessagingErrors.MessageDeleted;
        if (Kind != MessageKind.Text) return MessagingErrors.NotEditable;
        Body = body;
        EditedAtUtc = now;
        Preview = null;   // the link may have changed: the preview is fetched again
        return Result.Success();
    }

    public void Delete(DateTime now)
    {
        DeletedAtUtc = now;
        Body = null;
        Preview = null;
        _reactions.Clear();
        _attachments.Clear();
    }

    public void SetPreview(LinkPreview preview) => Preview = preview;

    /// <summary>One reaction per person: a new emoji replaces the old one, the same emoji removes it.</summary>
    public Result React(Guid userId, string emoji, DateTime now)
    {
        if (IsDeleted) return MessagingErrors.MessageDeleted;
        var existing = _reactions.SingleOrDefault(r => r.UserId == userId);
        if (existing is null) _reactions.Add(MessageReaction.Create(Id, userId, emoji, now));
        else if (existing.Emoji == emoji) _reactions.Remove(existing);
        else existing.Change(emoji, now);   // same row (the key is message + user): no delete/insert of one key in a single save
        return Result.Success();
    }

    public void RemoveReaction(Guid userId) => _reactions.RemoveAll(r => r.UserId == userId);
}

internal sealed class MessageAttachment
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid MessageId { get; private set; }
    public Guid MediaId { get; private set; }
    /// <summary>"Image" (GIFs included), "Video" or "File".</summary>
    public string Kind { get; private set; } = default!;
    public string ContentType { get; private set; } = default!;
    public string FileName { get; private set; } = default!;
    public long SizeBytes { get; private set; }
    public int Position { get; private set; }

    private MessageAttachment() { }

    public static MessageAttachment Create(Guid messageId, AttachmentInfo a, int position) =>
        new() { MessageId = messageId, MediaId = a.MediaId, Kind = a.Kind, ContentType = a.ContentType, FileName = a.FileName, SizeBytes = a.SizeBytes, Position = position };
}

internal sealed class MessageReaction
{
    public Guid MessageId { get; private set; }
    public Guid UserId { get; private set; }
    public string Emoji { get; private set; } = default!;
    public DateTime CreatedAtUtc { get; private set; }

    private MessageReaction() { }

    public static MessageReaction Create(Guid messageId, Guid userId, string emoji, DateTime now) =>
        new() { MessageId = messageId, UserId = userId, Emoji = emoji, CreatedAtUtc = now };

    public void Change(string emoji, DateTime now) { Emoji = emoji; CreatedAtUtc = now; }
}

internal sealed class LinkPreview
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid MessageId { get; private set; }
    public string Url { get; private set; } = default!;
    public string? Title { get; private set; }
    public string? Description { get; private set; }
    public string? ImageUrl { get; private set; }
    public string? SiteName { get; private set; }

    private LinkPreview() { }

    public static LinkPreview Create(Guid messageId, string url, string? title, string? description, string? imageUrl, string? siteName) =>
        new() { MessageId = messageId, Url = url, Title = title, Description = description, ImageUrl = imageUrl, SiteName = siteName };
}

internal sealed class Poll
{
    private readonly List<PollOption> _options = [];
    private readonly List<PollVote> _votes = [];

    /// <summary>The poll is the message: same id.</summary>
    public Guid MessageId { get; private set; }
    public string Question { get; private set; } = default!;
    public bool AllowMultiple { get; private set; }
    /// <summary>Anonymous: the API never tells who voted what (only counts, and each person's own answer). The votes are still stored, one per person.</summary>
    public bool IsAnonymous { get; private set; }
    public DateTime? ClosesAtUtc { get; private set; }
    public bool IsClosed { get; private set; }

    public IReadOnlyCollection<PollOption> Options => _options;
    public IReadOnlyCollection<PollVote> Votes => _votes;

    private Poll() { }

    public static Poll Create(Guid messageId, string question, IEnumerable<string> options, bool multiple, bool anonymous, DateTime? closesAt)
    {
        var p = new Poll { MessageId = messageId, Question = question, AllowMultiple = multiple, IsAnonymous = anonymous, ClosesAtUtc = closesAt };
        var position = 0;
        foreach (var text in options) p._options.Add(PollOption.Create(messageId, text, position++));
        return p;
    }

    public bool IsOpen(DateTime now) => !IsClosed && (ClosesAtUtc is null || ClosesAtUtc > now);

    public void Close() => IsClosed = true;

    /// <summary>Replaces this person's votes. An empty list removes them (changing one's mind).</summary>
    public Result Vote(Guid userId, IReadOnlyCollection<Guid> optionIds, DateTime now)
    {
        if (!IsOpen(now)) return MessagingErrors.PollClosed;
        var distinct = optionIds.Distinct().ToList();
        if (distinct.Any(id => _options.All(o => o.Id != id))) return Error.Validation("poll.option_invalid", "Unknown poll option.");
        if (!AllowMultiple && distinct.Count > 1) return Error.Validation("poll.single_choice", "This poll accepts a single answer.");

        _votes.RemoveAll(v => v.UserId == userId);
        foreach (var id in distinct) _votes.Add(PollVote.Create(MessageId, id, userId, now));
        return Result.Success();
    }
}

internal sealed class PollOption
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PollMessageId { get; private set; }
    public string Text { get; private set; } = default!;
    public int Position { get; private set; }

    private PollOption() { }

    public static PollOption Create(Guid pollMessageId, string text, int position) =>
        new() { PollMessageId = pollMessageId, Text = text, Position = position };
}

internal sealed class PollVote
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid PollMessageId { get; private set; }
    public Guid OptionId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private PollVote() { }

    public static PollVote Create(Guid pollMessageId, Guid optionId, Guid userId, DateTime now) =>
        new() { PollMessageId = pollMessageId, OptionId = optionId, UserId = userId, CreatedAtUtc = now };
}
