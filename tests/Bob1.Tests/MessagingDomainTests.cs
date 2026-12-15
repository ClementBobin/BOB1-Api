using System.Net;
using Bob1.Modules.Messaging.Application;
using Bob1.Modules.Messaging.Domain;

namespace Bob1.Tests;

public class MessagingDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_direct_chat_has_the_same_key_whoever_opens_it()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        Assert.Equal(Conversation.KeyOf(a, b), Conversation.KeyOf(b, a));
        Assert.Equal(Conversation.CreateDirect(a, b, Now).DirectKey, Conversation.CreateDirect(b, a, Now).DirectKey);
    }

    [Fact]
    public void The_last_admin_leaving_hands_the_group_to_the_oldest_member()
    {
        var admin = Guid.NewGuid();
        var member = Guid.NewGuid();
        var group = Conversation.CreateGroup("U13", null, admin, [member], Now);

        group.RemoveMember(admin, Now.AddMinutes(1));

        Assert.True(group.Active(member)!.IsAdmin);
        Assert.Null(group.Active(admin));
    }

    [Fact]
    public void A_member_who_left_can_be_added_back()
    {
        var admin = Guid.NewGuid();
        var member = Guid.NewGuid();
        var group = Conversation.CreateGroup("U13", null, admin, [member], Now);
        group.RemoveMember(member, Now);

        Assert.True(group.AddMember(member, Now.AddHours(1)));
        Assert.NotNull(group.Active(member));
        Assert.False(group.AddMember(member, Now.AddHours(2)));   // already in
    }

    [Fact]
    public void One_reaction_per_person_the_same_emoji_removes_it_a_new_one_replaces_it()
    {
        var message = Message.Text(Guid.NewGuid(), Guid.NewGuid(), "Salut", null, Now);
        var user = Guid.NewGuid();

        message.React(user, "👍", Now);
        Assert.Equal("👍", Assert.Single(message.Reactions).Emoji);

        message.React(user, "❤️", Now);
        Assert.Equal("❤️", Assert.Single(message.Reactions).Emoji);

        message.React(user, "❤️", Now);
        Assert.Empty(message.Reactions);
    }

    [Fact]
    public void Deleting_a_message_erases_its_content()
    {
        var message = Message.Text(Guid.NewGuid(), Guid.NewGuid(), "Salut https://example.com", null, Now);
        message.React(Guid.NewGuid(), "👍", Now);

        message.Delete(Now.AddMinutes(1));

        Assert.True(message.IsDeleted);
        Assert.Null(message.Body);
        Assert.Empty(message.Reactions);
        Assert.Equal("chat.message_deleted", message.Edit("x", Now).Error.Code);
    }

    private static Poll NewPoll(bool multiple, DateTime? closes = null) =>
        Message.CreatePoll(Guid.NewGuid(), Guid.NewGuid(), "Quel jour ?", ["Mardi", "Jeudi", "Samedi"], multiple, closes, Now).Poll!;

    [Fact]
    public void A_single_choice_poll_accepts_one_answer_and_replaces_the_previous_vote()
    {
        var poll = NewPoll(multiple: false);
        var user = Guid.NewGuid();
        var options = poll.Options.OrderBy(o => o.Position).Select(o => o.Id).ToList();

        Assert.True(poll.Vote(user, [options[0]], Now).IsSuccess);
        Assert.Equal("poll.single_choice", poll.Vote(user, [options[0], options[1]], Now).Error.Code);
        Assert.True(poll.Vote(user, [options[2]], Now).IsSuccess);

        Assert.Equal(options[2], Assert.Single(poll.Votes).OptionId);
    }

    [Fact]
    public void A_multiple_choice_poll_accepts_several_answers_and_an_empty_list_withdraws()
    {
        var poll = NewPoll(multiple: true);
        var user = Guid.NewGuid();
        var options = poll.Options.Select(o => o.Id).ToList();

        Assert.True(poll.Vote(user, options.Take(2).ToList(), Now).IsSuccess);
        Assert.Equal(2, poll.Votes.Count);
        Assert.True(poll.Vote(user, [], Now).IsSuccess);
        Assert.Empty(poll.Votes);
    }

    [Fact]
    public void An_unknown_option_a_closed_poll_and_an_expired_poll_refuse_votes()
    {
        var poll = NewPoll(multiple: false);
        Assert.Equal("poll.option_invalid", poll.Vote(Guid.NewGuid(), [Guid.NewGuid()], Now).Error.Code);

        poll.Close();
        Assert.Same(MessagingErrors.PollClosed, poll.Vote(Guid.NewGuid(), [poll.Options.First().Id], Now).Error);

        var expired = NewPoll(multiple: false, closes: Now.AddHours(1));
        Assert.True(expired.IsOpen(Now));
        Assert.False(expired.IsOpen(Now.AddHours(2)));
    }

    [Theory]
    [InlineData("Regardez https://example.com/page, c'est bien", "https://example.com/page")]
    [InlineData("(voir https://example.com/a?b=1)", "https://example.com/a?b=1")]
    [InlineData("pas de lien ici", null)]
    [InlineData("ftp://example.com/file", null)]
    public void The_first_web_link_is_found(string text, string? expected) =>
        Assert.Equal(expected, LinkPreviewFetcher.FirstUrl(text));

    [Fact]
    public void Open_graph_tags_build_the_preview()
    {
        const string html = """
            <html><head><title>Fallback</title>
            <meta property="og:title" content="Match &amp; résultats">
            <meta property="og:description" content="Le récap">
            <meta property="og:image" content="/img/cover.png">
            </head></html>
            """;

        var preview = LinkPreviewFetcher.Parse(html, new Uri("https://club.example/news/1"), "https://club.example/news/1");

        Assert.NotNull(preview);
        Assert.Equal("Match & résultats", preview!.Title);
        Assert.Equal("Le récap", preview.Description);
        Assert.Equal("https://club.example/img/cover.png", preview.ImageUrl);
        Assert.Equal("club.example", preview.SiteName);
    }

    [Fact]
    public void A_page_without_any_metadata_has_no_preview() =>
        Assert.Null(LinkPreviewFetcher.Parse("<html><body>hi</body></html>", new Uri("https://x.example"), "https://x.example"));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("169.254.169.254", false)]   // cloud metadata
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Only_public_addresses_are_fetched(string ip, bool expected) =>
        Assert.Equal(expected, SafeConnect.IsPublic(IPAddress.Parse(ip)));
}
