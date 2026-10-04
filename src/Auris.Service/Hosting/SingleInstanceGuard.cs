namespace Auris.Service.Hosting;

/// <summary>
/// Primary single-instance guard (docs/service/07-startup.md §7 step 0): an exclusive lock on a file inside the data directory,
/// held for the whole process lifetime and released by the OS if the process dies. The data directory
/// (state.json, settings.json, logs) and the Pods' USB devices are the resources that must never be
/// shared — not the pipe name, which is only a configuration value, so a development instance with its
/// own data directory and pipe name may run alongside the installed service.
/// </summary>
public static class SingleInstanceGuard
{
    private const string LockFileName = ".lock";

    /// <summary>
    /// Attempts to exclusively lock <c>&lt;dataDirectory&gt;\.lock</c>. On success, <paramref name="handle"/>
    /// must be kept referenced (e.g. registered in DI as a singleton) for the process lifetime — disposing
    /// it releases the lock, and letting it become unreachable risks an early GC finalization doing the same.
    /// </summary>
    public static bool TryAcquire(string dataDirectory, out FileStream? handle, out string? error)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, LockFileName);

        try
        {
            handle = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            error = null;
            return true;
        }
        catch (IOException)
        {
            handle = null;
            error = $"Data directory '{dataDirectory}' is already in use by another Auris Service instance (lock file '{path}' is held by it).";
            return false;
        }
    }
}
