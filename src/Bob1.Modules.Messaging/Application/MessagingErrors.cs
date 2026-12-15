namespace Bob1.Modules.Messaging.Application;

internal static class MessagingErrors
{
    public static readonly Error ConversationNotFound = Error.NotFound("chat.conversation_not_found", "Conversation not found.");
    public static readonly Error MessageNotFound = Error.NotFound("chat.message_not_found", "Message not found.");
    public static readonly Error UserNotFound = Error.NotFound("chat.user_not_found", "User not found.");
    public static readonly Error NotAMember = Error.Forbidden("chat.not_a_member", "You are not part of this conversation.");
    public static readonly Error NotGroupAdmin = Error.Forbidden("chat.not_group_admin", "Only a group admin can do this.");
    public static readonly Error NotAllowedToContact = Error.Forbidden("chat.contact_not_allowed", "You can only write to people of your teams, their coaches and parents.");
    public static readonly Error GroupCreationDenied = Error.Forbidden("chat.group_creation_denied", "Only staff and admins create groups.");
    public static readonly Error NotAGroup = Error.Conflict("chat.not_a_group", "This is not a group conversation.");
    public static readonly Error MessageDeleted = Error.Conflict("chat.message_deleted", "This message was deleted.");
    public static readonly Error NotEditable = Error.Conflict("chat.not_editable", "This message cannot be edited.");
    public static readonly Error EditWindowPassed = Error.Conflict("chat.edit_window_passed", "A message can only be edited for 15 minutes.");
    public static readonly Error NotYourMessage = Error.Forbidden("chat.not_your_message", "You can only change your own messages.");
    public static readonly Error NotAPoll = Error.Conflict("chat.not_a_poll", "This message is not a poll.");
    public static readonly Error PollClosed = Error.Conflict("poll.closed", "This poll is closed.");
    public static readonly Error SelfConversation = Error.Validation("chat.self_conversation", "You cannot write to yourself.");
}
