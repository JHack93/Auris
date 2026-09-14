using Auris.Service.Hosting;

namespace Auris.Service.Tests.Hosting;

/// <summary>src/Auris.Service/CLAUDE.md §7 step 0 (single-instance guard).</summary>
public class SingleInstanceGuardTests
{
    private static string CreateScratchDirectory() =>
        Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void TryAcquire_OnAFreshDirectory_Succeeds()
    {
        var directory = CreateScratchDirectory();

        var acquired = SingleInstanceGuard.TryAcquire(directory, out var handle, out var error);

        Assert.True(acquired);
        Assert.NotNull(handle);
        Assert.Null(error);
        Assert.True(File.Exists(Path.Combine(directory, ".lock")));
        handle!.Dispose();
    }

    [Fact]
    public void TryAcquire_WhileAnotherHandleHoldsTheSameDirectory_Fails()
    {
        var directory = CreateScratchDirectory();
        Assert.True(SingleInstanceGuard.TryAcquire(directory, out var first, out _));

        var acquired = SingleInstanceGuard.TryAcquire(directory, out var second, out var error);

        Assert.False(acquired);
        Assert.Null(second);
        Assert.Contains(directory, error);
        first!.Dispose();
    }

    [Fact]
    public void TryAcquire_AfterTheHoldingHandleIsDisposed_Succeeds()
    {
        var directory = CreateScratchDirectory();
        Assert.True(SingleInstanceGuard.TryAcquire(directory, out var first, out _));
        first!.Dispose();

        var acquired = SingleInstanceGuard.TryAcquire(directory, out var second, out var error);

        Assert.True(acquired);
        Assert.Null(error);
        second!.Dispose();
    }

    [Fact]
    public void TryAcquire_TwoDifferentDirectories_BothSucceed()
    {
        var a = CreateScratchDirectory();
        var b = CreateScratchDirectory();

        Assert.True(SingleInstanceGuard.TryAcquire(a, out var handleA, out _));
        Assert.True(SingleInstanceGuard.TryAcquire(b, out var handleB, out _));

        handleA!.Dispose();
        handleB!.Dispose();
    }
}
