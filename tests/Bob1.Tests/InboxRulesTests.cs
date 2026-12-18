using Bob1.Modules.Notifications.Domain;

namespace Bob1.Tests;

public class InboxRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    private static Notification Notice(DateTime? expires = null, bool recurring = false) =>
        Notification.Create("broadcast", "t", "b", null, Now.AddDays(-1), visibleInAdmin: false, expiresAtUtc: expires, recurring: recurring, recurrenceHours: recurring ? 24 : null);

    [Fact]
    public void A_notification_without_expiry_leaves_the_inbox_once_seen() =>
        Assert.True(Notice().CanLeaveInboxOnceRead(Now));

    [Fact]
    public void A_notification_with_a_future_expiry_stays_until_the_date_passes() =>
        Assert.False(Notice(expires: Now.AddDays(3)).CanLeaveInboxOnceRead(Now));

    [Fact]
    public void A_notification_whose_expiry_passed_leaves_once_seen() =>
        Assert.True(Notice(expires: Now.AddHours(-1)).CanLeaveInboxOnceRead(Now));

    [Fact]
    public void A_recurring_notification_leaves_once_seen_and_comes_back_when_re_sent() =>
        Assert.True(Notice(expires: Now.AddDays(3), recurring: true).CanLeaveInboxOnceRead(Now));

    [Fact]
    public void Removing_a_notice_keeps_its_read_date_and_is_done_once()
    {
        var row = UserNotification.Create(Guid.NewGuid(), Guid.NewGuid(), Now.AddDays(-1));
        row.MarkRead(Now);
        row.Remove(Now);
        row.Remove(Now.AddHours(1));

        Assert.Equal(Now, row.ReadAtUtc);
        Assert.Equal(Now, row.RemovedAtUtc);
    }
}
