namespace Auris.Nexus.State;

/// <summary>
/// What a notification is (docs/nexus/05-screens.md §5.9). An <see cref="Event"/> happened and is done; a
/// <see cref="Condition"/> is true until something reports it is not, and only then leaves the Active list.
/// </summary>
public enum NotificationKind
{
    Event,
    Condition,
}

/// <summary>Declared from least to most severe: <see cref="NotificationCenter.ActiveTone"/> takes the highest.</summary>
public enum NotificationTone
{
    Info,
    Success,
    Warning,
    Danger,
}

/// <summary>
/// A UI string as a resource key and its arguments, never as finished text: the language can change while a
/// notification is on screen (docs/nexus/09-localization.md §9), and a stored sentence would stay in the old one.
/// </summary>
public sealed record NotificationText(string Key, params object[] Args)
{
    /// <summary>By value, arguments included: the generated equality would compare the array by reference.</summary>
    public bool Equals(NotificationText? other) =>
        other is not null && Key == other.Key && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => HashCode.Combine(Key, Args.Length);
}

/// <summary>What a notification offers to do about itself. Shown only while it is active.</summary>
public sealed record NotificationAction(NotificationText Label, Func<Task> Run);

/// <summary>
/// One notification. Immutable: every change replaces it, so a component rendering one can never see it change
/// half-way. <paramref name="Detail"/> is text from elsewhere (a Service error message) shown as it came.
/// <paramref name="Operation"/> is the process it is about, read live while it runs.
/// </summary>
public sealed record Notification(
    Guid Id,
    NotificationKind Kind,
    NotificationTone Tone,
    NotificationText Title,
    string? Detail,
    NotificationAction? Action,
    DateTimeOffset RaisedAt,
    string? ConditionKey = null,
    NotificationText? ResolvedTitle = null,
    DateTimeOffset? ResolvedAt = null,
    bool IsRead = false,
    bool ToastVisible = true,
    INotificationOperation? Operation = null)
{
    /// <summary>A condition still true. Everything else is history.</summary>
    public bool IsActive => Kind == NotificationKind.Condition && ResolvedAt is null;

    /// <summary>
    /// Whether its toast hides by itself: everything but an active condition, which stays on screen until the user
    /// dismisses it, because the problem it describes is still there.
    /// </summary>
    public bool AutoHides => !IsActive;
}

/// <summary>
/// Nexus's notifications, for the session (docs/nexus/05-screens.md §5.9): the toasts, the bell's count and the panel all read this one
/// store. Kept in memory only — on the next launch every active condition is rebuilt from Service anyway, and past
/// events describe a session that is over.
///
/// Written from pipe threads (a producer reacting to an event) and read from the renderer, so every member takes
/// the lock; <see cref="Changed"/> is raised outside it, coarse, like <see cref="NexusState.Changed"/>.
/// </summary>
public sealed class NotificationCenter(TimeProvider? timeProvider = null)
{
    /// <summary>History beyond this is dropped, oldest first. Active conditions never count against it.</summary>
    public const int HistoryCapacity = 100;

    /// <summary>At most this many toasts on screen at once; the rest are in the panel.</summary>
    public const int VisibleToastLimit = 3;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly List<Notification> _items = [];

    public event Action? Changed;

    /// <summary>Conditions still true, newest first.</summary>
    public IReadOnlyList<Notification> Active => Read(items => items.Where(n => n.IsActive).OrderByDescending(n => n.RaisedAt));

    /// <summary>Events and resolved conditions, newest first — by when they last changed, so a resolution comes to the top.</summary>
    public IReadOnlyList<Notification> History =>
        Read(items => items.Where(n => !n.IsActive).OrderByDescending(n => n.ResolvedAt ?? n.RaisedAt));

    /// <summary>The toasts to show, oldest first, so the newest renders last — at the bottom of an upward-growing stack.</summary>
    public IReadOnlyList<Notification> Toasts =>
        Read(items => items.Where(n => n.ToastVisible).OrderBy(Shown).TakeLast(VisibleToastLimit));

    public int UnreadCount => Read(items => items.Where(n => !n.IsRead)).Count;

    public bool HasActive => Read(items => items.Where(n => n.IsActive)).Count > 0;

    /// <summary>The most severe tone among the active conditions, or null when none is active: what the bell shows.</summary>
    public NotificationTone? ActiveTone => Read(items => items.Where(n => n.IsActive)).Select(n => (NotificationTone?)n.Tone).Max();

    /// <summary>Something happened. Its toast hides by itself; it stays in the panel's history.</summary>
    public Guid RaiseEvent(NotificationTone tone, NotificationText title, string? detail = null)
    {
        var notification = new Notification(Guid.NewGuid(), NotificationKind.Event, tone, title, detail, null, _time.GetUtcNow());
        Mutate(items =>
        {
            items.Add(notification);
            Trim(items);
            return true;
        });
        return notification.Id;
    }

    /// <summary>
    /// Something is wrong and stays wrong until <see cref="Resolve"/> is called with the same key. Raising a condition
    /// that is already active updates its text in place — no second entry, no second toast, and its read state kept —
    /// so a producer can simply re-assert what it sees on every change.
    /// </summary>
    public void RaiseCondition(
        string key,
        NotificationTone tone,
        NotificationText title,
        NotificationText resolvedTitle,
        string? detail = null,
        NotificationAction? action = null,
        INotificationOperation? operation = null) =>
        Mutate(items =>
        {
            var index = items.FindIndex(n => n.IsActive && n.ConditionKey == key);
            if (index >= 0)
            {
                var current = items[index];
                if (current.Tone == tone && current.Title == title && current.ResolvedTitle == resolvedTitle
                    && current.Detail == detail && (current.Action is null) == (action is null)
                    && ReferenceEquals(current.Operation, operation))
                {
                    return false; // the same condition re-asserted: the common case, and not a change
                }

                items[index] = current with
                {
                    Tone = tone, Title = title, ResolvedTitle = resolvedTitle, Detail = detail, Action = action, Operation = operation,
                };
                return true;
            }

            items.Add(new Notification(
                Guid.NewGuid(), NotificationKind.Condition, tone, title, detail, action, _time.GetUtcNow(), key, resolvedTitle,
                Operation: operation));
            return true;
        });

    /// <summary>
    /// The condition with this key is no longer true: it moves to history, marked resolved, and shows a short toast
    /// saying so, which hides by itself. Unread again, since the user has not seen it end. No-op if none is active.
    /// </summary>
    public void Resolve(string key) =>
        Mutate(items =>
        {
            var index = items.FindIndex(n => n.IsActive && n.ConditionKey == key);
            if (index < 0)
            {
                return false;
            }

            items[index] = items[index] with { ResolvedAt = _time.GetUtcNow(), IsRead = false, ToastVisible = true };
            Trim(items);
            return true;
        });

    /// <summary>
    /// The condition with this key no longer applies to anything — what it was about is gone (a forgotten Pod) — so it
    /// is removed without a resolution: "resolved" would claim good news nobody can see. No-op if none is active.
    /// </summary>
    public void Withdraw(string key) => Mutate(items => items.RemoveAll(n => n.IsActive && n.ConditionKey == key) > 0);

    /// <summary>Hides a toast. A dismissed condition stays active in the panel: dismissing it does not make it untrue.</summary>
    public void DismissToast(Guid id) => Update(id, n => n with { ToastVisible = false });

    /// <summary>The panel was opened, which shows everything a toast would: every toast is put away, conditions included.</summary>
    public void DismissAllToasts() =>
        Mutate(items =>
        {
            var changed = false;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].ToastVisible)
                {
                    items[i] = items[i] with { ToastVisible = false };
                    changed = true;
                }
            }

            return changed;
        });

    /// <summary>The panel was opened: everything in it has been seen.</summary>
    public void MarkAllRead() =>
        Mutate(items =>
        {
            var changed = false;
            for (var i = 0; i < items.Count; i++)
            {
                if (!items[i].IsRead)
                {
                    items[i] = items[i] with { IsRead = true };
                    changed = true;
                }
            }

            return changed;
        });

    /// <summary>Empties the history. Active conditions stay: they leave only by resolving.</summary>
    public void ClearHistory() => Mutate(items => items.RemoveAll(n => !n.IsActive) > 0);

    /// <summary>When a notification's toast appeared, which orders the stack: a resolution re-shows an old entry.</summary>
    private static DateTimeOffset Shown(Notification n) => n.ResolvedAt ?? n.RaisedAt;

    private static void Trim(List<Notification> items)
    {
        var history = items.Where(n => !n.IsActive).OrderBy(Shown).ToList();
        foreach (var oldest in history.Take(Math.Max(0, history.Count - HistoryCapacity)))
        {
            items.Remove(oldest);
        }
    }

    private void Update(Guid id, Func<Notification, Notification> change) =>
        Mutate(items =>
        {
            var index = items.FindIndex(n => n.Id == id);
            if (index < 0)
            {
                return false;
            }

            var updated = change(items[index]);
            if (updated == items[index])
            {
                return false;
            }

            items[index] = updated;
            return true;
        });

    private void Mutate(Func<List<Notification>, bool> mutation)
    {
        bool changed;
        lock (_gate)
        {
            changed = mutation(_items);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private List<Notification> Read(Func<IEnumerable<Notification>, IEnumerable<Notification>> query)
    {
        lock (_gate)
        {
            return [.. query(_items)];
        }
    }
}
