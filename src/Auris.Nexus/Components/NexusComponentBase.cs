using Auris.Nexus.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace Auris.Nexus.Components;

/// <summary>
/// The base every Razor component in Nexus derives from, for exactly two reasons.
///
/// The first is <see cref="T"/>: §9 makes every UI string a keyed lookup, and a component that had to
/// <c>@inject</c> the localizer itself would forget to. Injecting it once here means a missing key is impossible
/// to get by omission — a component either has the localizer or does not compile.
///
/// The second is <see cref="Subscribe"/>. Nexus's state mirror raises one coarse <c>Changed</c> (State/NexusState.cs)
/// and several screens listen to it; every one of them needs the same marshal-to-the-renderer-then-render dance and
/// the matching unsubscribe on dispose. Written once, it cannot be half-written per screen — a leaked handler on a
/// singleton that outlives the page is the exact bug this shape removes.
/// </summary>
public abstract class NexusComponentBase : ComponentBase, IDisposable
{
    private readonly List<Action> _unsubscribes = [];

    [Inject]
    protected IStringLocalizer<UiText> T { get; set; } = default!;

    /// <summary>
    /// Re-renders this component whenever <paramref name="source"/> fires, and detaches on dispose. The handler is
    /// marshalled through <see cref="ComponentBase.InvokeAsync(Action)"/> because these events are raised from the
    /// pipe's own read loop, which is not the renderer's thread.
    /// </summary>
    protected void Subscribe(Action<Action> subscribe, Action<Action> unsubscribe)
    {
        void Handler() => InvokeAsync(StateHasChanged);

        subscribe(Handler);
        _unsubscribes.Add(() => unsubscribe(Handler));
    }

    protected virtual void OnDisposing()
    {
    }

    public void Dispose()
    {
        foreach (var unsubscribe in _unsubscribes)
        {
            unsubscribe();
        }

        _unsubscribes.Clear();
        OnDisposing();
        GC.SuppressFinalize(this);
    }
}
