using Auris.Nexus.State;

namespace Auris.Nexus.Updates;

/// <summary>
/// "Auris X is available" and "Language updates are available" (docs/nexus/11-updates.md §11, docs/nexus/05-screens.md §5.9): conditions with
/// Update as their action. The app update opens the Quick / Customise choice; the package update runs at once. When both
/// are available only the app is offered: its installer brings the newest packages too.
///
/// Re-asserted on every change of the checker and the installer, like the firmware notifier; an offer that goes away
/// (installed, superseded, or no longer found) is withdrawn rather than resolved, because a successful app update
/// restarts Nexus and a successful packages update does too — there is no later moment to say "done" in.
/// </summary>
public sealed class UpdateNotifier : IDisposable
{
    private const string AppKey = "update/app";
    private const string PackagesKey = "update/packages";

    private readonly UpdateChecker _checker;
    private readonly UpdateInstaller _installer;
    private readonly NotificationCenter _notifications;

    public UpdateNotifier(UpdateChecker checker, UpdateInstaller installer, NotificationCenter notifications)
    {
        _checker = checker;
        _installer = installer;
        _notifications = notifications;

        _checker.Changed += Evaluate;
        _installer.Changed += Evaluate;
        Evaluate();
    }

    private void Evaluate()
    {
        if (_checker.AppUpdate is { } app)
        {
            _notifications.RaiseCondition(
                AppKey,
                NotificationTone.Info,
                new NotificationText("Notify_AppUpdateAvailable", app.Version.ToString()),
                new NotificationText("Notify_AppUpdateAvailable", app.Version.ToString()),
                action: new NotificationAction(new NotificationText("Notify_Update"), () =>
                {
                    _installer.RequestPrompt();
                    return Task.CompletedTask;
                }));
            _notifications.Withdraw(PackagesKey);
            return;
        }

        _notifications.Withdraw(AppKey);
        var packages = _checker.PackageUpdates;
        if (packages.Count > 0)
        {
            var names = string.Join(", ", packages.Select(p => p.Package.Name ?? p.Package.Id));
            _notifications.RaiseCondition(
                PackagesKey,
                NotificationTone.Info,
                new NotificationText("Notify_PackagesAvailable", names),
                new NotificationText("Notify_PackagesAvailable", names),
                action: new NotificationAction(new NotificationText("Notify_Update"), _installer.UpdatePackagesAsync));
        }
        else
        {
            _notifications.Withdraw(PackagesKey);
        }
    }

    public void Dispose()
    {
        _checker.Changed -= Evaluate;
        _installer.Changed -= Evaluate;
    }
}
