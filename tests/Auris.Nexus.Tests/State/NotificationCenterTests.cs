using Auris.Nexus.State;

namespace Auris.Nexus.Tests.State;

/// <summary>docs/nexus/05-screens.md §5.9: events and conditions, and what dismissing, reading and resolving do to each.</summary>
public class NotificationCenterTests
{
    private static readonly NotificationText Down = new("Notify_PodDiscoveryDown");
    private static readonly NotificationText Restored = new("Notify_PodDiscoveryRestored");

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(int seconds = 1) => Now = Now.AddSeconds(seconds);
    }

    [Fact]
    public void AnEvent_IsHistoryFromTheStart_AndItsToastHidesByItself()
    {
        var center = new NotificationCenter();

        center.RaiseEvent(NotificationTone.Info, new NotificationText("Notify_Title"));

        var item = Assert.Single(center.History);
        Assert.Empty(center.Active);
        Assert.True(item.AutoHides);
        Assert.Single(center.Toasts);
        Assert.Equal(1, center.UnreadCount);
    }

    [Fact]
    public void ACondition_StaysActiveWhenItsToastIsDismissed()
    {
        var center = new NotificationCenter();
        center.RaiseCondition("source/Pod/winusb", NotificationTone.Danger, Down, Restored);
        var toast = Assert.Single(center.Toasts);
        Assert.False(toast.AutoHides);

        center.DismissToast(toast.Id);

        Assert.Empty(center.Toasts);
        Assert.Single(center.Active);
        Assert.True(center.HasActive);
    }

    [Fact]
    public void ReAssertingAnActiveCondition_ChangesNothing_AndRaisesNoSecondToast()
    {
        var center = new NotificationCenter();
        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored, "winusb: boom");
        center.DismissToast(center.Toasts.Single().Id);
        center.MarkAllRead();
        var changes = 0;
        center.Changed += () => changes++;

        center.RaiseCondition("k", NotificationTone.Danger, new NotificationText("Notify_PodDiscoveryDown"), Restored, "winusb: boom");

        Assert.Equal(0, changes);
        Assert.Single(center.Active);
        Assert.Empty(center.Toasts);
        Assert.Equal(0, center.UnreadCount);
    }

    [Fact]
    public void ANewDetail_UpdatesTheActiveConditionInPlace()
    {
        var center = new NotificationCenter();
        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored, "first");

        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored, "second");

        Assert.Equal("second", Assert.Single(center.Active).Detail);
    }

    [Fact]
    public void Resolving_MovesTheConditionToHistory_UnreadAndWithAToastThatHidesByItself()
    {
        var time = new ManualTime();
        var center = new NotificationCenter(time);
        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored);
        center.DismissAllToasts();
        center.MarkAllRead();
        time.Advance(30);

        center.Resolve("k");

        Assert.Empty(center.Active);
        Assert.False(center.HasActive);
        var resolved = Assert.Single(center.History);
        Assert.Equal(time.Now, resolved.ResolvedAt);
        Assert.Equal(Restored, resolved.ResolvedTitle);
        Assert.True(Assert.Single(center.Toasts).AutoHides);
        Assert.Equal(1, center.UnreadCount);
    }

    [Fact]
    public void ResolvingAKeyWithNothingActive_IsANoOp()
    {
        var center = new NotificationCenter();
        var changes = 0;
        center.Changed += () => changes++;

        center.Resolve("nothing");

        Assert.Equal(0, changes);
    }

    [Fact]
    public void AConditionRaisedAgainAfterResolving_IsANewEntry()
    {
        var center = new NotificationCenter();
        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored);
        center.Resolve("k");

        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored);

        Assert.Single(center.Active);
        Assert.Single(center.History);
    }

    [Fact]
    public void ClearingHistory_KeepsActiveConditions()
    {
        var center = new NotificationCenter();
        center.RaiseEvent(NotificationTone.Info, Down);
        center.RaiseCondition("k", NotificationTone.Danger, Down, Restored);

        center.ClearHistory();

        Assert.Empty(center.History);
        Assert.Single(center.Active);
    }

    [Fact]
    public void Toasts_AreOldestFirst_SoTheNewestRendersAtTheBottom_AndCappedToTheNewest()
    {
        var time = new ManualTime();
        var center = new NotificationCenter(time);
        var ids = new List<Guid>();
        for (var i = 0; i < NotificationCenter.VisibleToastLimit + 2; i++)
        {
            ids.Add(center.RaiseEvent(NotificationTone.Info, new NotificationText("Notify_Title", i)));
            time.Advance();
        }

        Assert.Equal(ids.TakeLast(NotificationCenter.VisibleToastLimit), center.Toasts.Select(t => t.Id));
    }

    [Fact]
    public void History_IsCapped_DroppingTheOldest()
    {
        var time = new ManualTime();
        var center = new NotificationCenter(time);
        var first = center.RaiseEvent(NotificationTone.Info, Down);
        for (var i = 0; i < NotificationCenter.HistoryCapacity; i++)
        {
            time.Advance();
            center.RaiseEvent(NotificationTone.Info, Down);
        }

        Assert.Equal(NotificationCenter.HistoryCapacity, center.History.Count);
        Assert.DoesNotContain(center.History, n => n.Id == first);
    }

    [Fact]
    public void Text_ComparesByValue_ArgumentsIncluded()
    {
        Assert.Equal(new NotificationText("K", 1, "a"), new NotificationText("K", 1, "a"));
        Assert.NotEqual(new NotificationText("K", 1), new NotificationText("K", 2));
    }

    [Fact]
    public void ActiveTone_IsTheMostSevereActiveCondition_AndNullWithoutOne()
    {
        var center = new NotificationCenter();
        Assert.Null(center.ActiveTone);

        center.RaiseCondition("info", NotificationTone.Info, Down, Restored);
        Assert.Equal(NotificationTone.Info, center.ActiveTone);

        center.RaiseCondition("danger", NotificationTone.Danger, Down, Restored);
        center.RaiseCondition("warning", NotificationTone.Warning, Down, Restored);
        Assert.Equal(NotificationTone.Danger, center.ActiveTone);

        center.Resolve("danger");
        Assert.Equal(NotificationTone.Warning, center.ActiveTone);

        center.Resolve("warning");
        center.Resolve("info");
        Assert.Null(center.ActiveTone);
    }
}
