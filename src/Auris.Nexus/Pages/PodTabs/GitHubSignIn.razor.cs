using System.Net.Http;
using Auris.Nexus.Firmware;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Auris.Nexus.Pages.PodTabs;

public partial class GitHubSignIn
{
    [Inject] private GitHubSource GitHub { get; set; } = default!;

    [Inject] private FirmwareCatalog Catalog { get; set; } = default!;

    private DeviceCode? _device;
    private CancellationTokenSource? _wait;
    private bool _tokenMode;
    private string _token = "";
    private bool _busy;
    private bool _copied;
    private (string Key, string Detail)? _error;

    private async Task SignInAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            _device = await GitHub.StartDeviceFlowAsync();
        }
        catch (Exception ex) when (ex is GitHubSignInException or HttpRequestException or TaskCanceledException)
        {
            _error = ErrorOf(ex);
            return;
        }
        finally
        {
            _busy = false;
        }

        // Blazor renders a handler's component when the handler first yields and when it ends, not in between: the wait
        // below can last until the code expires (~15 minutes), so without this the code never appeared and the button
        // stayed disabled, as the first yield had left it (found 2026-10-14, the first live sign-in).
        StateHasChanged();

        _wait?.Cancel();
        var wait = _wait = new CancellationTokenSource();
        try
        {
            await GitHub.CompleteDeviceFlowAsync(_device, wait.Token);
            await Catalog.CheckAsync();
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            // The user cancelled, or left the page.
        }
        catch (Exception ex) when (ex is GitHubSignInException or HttpRequestException or TaskCanceledException)
        {
            _error = ErrorOf(ex);
        }
        finally
        {
            if (ReferenceEquals(_wait, wait))
            {
                _device = null;
            }
        }
    }

    private void CancelSignIn()
    {
        _wait?.Cancel();
        _device = null;
    }

    /// <summary>Back to the choice between signing in and a token, dropping whatever was typed.</summary>
    private void CancelToken()
    {
        _tokenMode = false;
        _token = "";
        _error = null;
    }

    private async Task ApplyTokenAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            await GitHub.UseTokenAsync(_token);
            _token = "";
            await Catalog.CheckAsync();
        }
        catch (Exception ex) when (ex is GitHubSignInException or HttpRequestException or TaskCanceledException)
        {
            _error = ErrorOf(ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private Task OnTokenKeyDown(KeyboardEventArgs e) =>
        e.Key == "Enter" && !string.IsNullOrWhiteSpace(_token) ? ApplyTokenAsync() : Task.CompletedTask;

    private void CopyCode()
    {
        if (_device is { } device)
        {
            // The WPF clipboard needs the window's own STA thread, as on the Info page.
            System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.Clipboard.SetText(device.UserCode));
            _copied = true;
        }
    }

    /// <summary>What GitHub refused is worded by its key; a network failure's own message is only a detail (<see cref="DevDetail"/>).</summary>
    private static (string Key, string Detail) ErrorOf(Exception ex) =>
        ex is GitHubSignInException signIn ? (signIn.Key, "") : ("GitHub_ErrorNetwork", ex.Message);

    protected override void OnDisposing() => _wait?.Cancel();
}
