using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Pages.CardTabs;

public partial class CardGeneralTab
{
    [Parameter, EditorRequired] public AudioInfo Card { get; set; } = default!;

    private PodInfo? _owner;
    private string _nameField = "";
    private string _savedName = "";
    private string? _message;
    private string? _detail;
    private bool _busy;

    private bool _nameDirty => _nameField != _savedName;

    protected override void OnInitialized() =>
        Subscribe(h => State.Changed += h, h => State.Changed -= h);

    protected override void OnParametersSet()
    {
        _owner = Card.PairedSerials.FirstOrDefault() is { } serial ? State.FindPod(serial) : null;

        // Re-seed the field only when the saved name really changed, so a pushed event never undoes typing.
        var currentName = Card.Name ?? "";
        if (currentName != _savedName)
        {
            _savedName = currentName;
            _nameField = currentName;
        }
    }

    private async Task SaveNameAsync()
    {
        _busy = true;
        _message = null;
        _detail = null;
        try
        {
            await Client.SetAudioNameAsync(Card.Id, _nameField);
            _savedName = _nameField;
        }
        catch (NexusCommandException ex)
        {
            _message = T["Error_CommandFailed"];
            _detail = ex.ServiceMessage ?? ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }
}
