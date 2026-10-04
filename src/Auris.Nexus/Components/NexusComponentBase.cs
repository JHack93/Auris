using Auris.Nexus.Resources;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace Auris.Nexus.Components;

/// <summary>
/// The base every Razor component in Nexus derives from, for exactly two reasons.
///
/// The first is <see cref="T"/>: docs/nexus/09-localization.md §9 makes every UI string a keyed lookup, and a component that had to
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
    /// Re-derives and re-renders this component whenever the source fires, and detaches on dispose. The handler is
    /// marshalled through <see cref="ComponentBase.InvokeAsync(Action)"/> because these events are raised from the
    /// pipe's own read loop, which is not the renderer's thread.
    ///
    /// "Re-derives" is the part that matters: every screen computes its view in <c>OnParametersSet</c> — the Pod
    /// or card it shows, its pair, the sorted lists — from its route parameters plus the state mirror, and each one
    /// is written to be re-run on a push (the ones with an edit in progress guard it). Blazor only calls
    /// <c>OnParametersSet</c> when parameters arrive, and a page's route parameters do not change when state does,
    /// so a bare <c>StateHasChanged</c> re-rendered the *old* derived view: a card moved to another Pod kept showing
    /// its previous owner, and a Pod paired a moment ago kept its unpaired preview, until the user navigated away.
    /// </summary>
    protected void Subscribe(Action<Action> subscribe, Action<Action> unsubscribe)
    {
        void Handler() => InvokeAsync(() =>
        {
            OnParametersSet();
            StateHasChanged();
        });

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
