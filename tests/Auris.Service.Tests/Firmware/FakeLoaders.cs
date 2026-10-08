using System.Collections.Concurrent;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>Boards in their loader for flow tests: one fake board per serial; a serial in <see cref="InUse"/> cannot be opened, as when another program holds it.</summary>
internal sealed class FakeLoaders : ILoaderOpener
{
    private readonly ConcurrentDictionary<string, FakePicoboot> _boards = new();

    public ConcurrentBag<string> InUse { get; } = [];

    private readonly ConcurrentDictionary<string, TaskCompletionSource> _opened = new();

    public Task OpenedAsync(string serial) =>
        _opened.GetOrAdd(serial, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(TimeSpan.FromSeconds(5));

    public static string PathOf(string serial) => $@"\\?\usb#vid_2e8a&pid_000f#{serial}#loader";

    public void Add(string serial) => _boards.GetOrAdd(serial, _ => new FakePicoboot());

    public FakePicoboot Flash(string serial) => _boards[serial];

    public Task<IPicoboot> OpenAsync(string devicePath, CancellationToken cancellationToken)
    {
        var serial = _boards.Keys.Single(s => devicePath == PathOf(s));
        _opened.GetOrAdd(serial, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        if (InUse.Contains(serial))
        {
            throw new IOException("in use");
        }

        return Task.FromResult<IPicoboot>(_boards[serial]);
    }
}
