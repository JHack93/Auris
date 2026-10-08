using Auris.Contracts.Firmware;
using Auris.Service.Firmware;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// What a board in its loader holds: its flash size and the Auris image in it, if any (docs/root/05-interoperability.md §5.8).
/// <c>InUse</c>: another program holds the loader, so nothing could be read.
/// </summary>
public sealed record LoaderReport(long? FlashSizeBytes, PicobinImage.BinaryInfo? AurisImage, bool InUse);

/// <summary>
/// Reads boards in their loader, once per arrival, for whoever needs it: a known Pod's entry (is it still an Auris Pod,
/// docs/service/23-pod-firmware-update.md §23.4) and Pod setup's candidate list. One reader, because WinUSB opens a loader
/// for one caller at a time: two reads of the same board would leave one of them seeing it "in use". Orchestrator-thread only;
/// the I/O runs off it (docs/service/04-concurrency.md §4) and comes back as <see cref="LoaderInspected"/>. Who may be read is the
/// callers' rule: an unknown board only during detection (docs/root/05-interoperability.md §5.8).
/// </summary>
public sealed class LoaderInspector(IOrchestratorInbox inbox, ILoaderOpener opener, ILogger<LoaderInspector> logger)
{
    private readonly Dictionary<string, LoaderReport> _reports = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reading = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _readAgain = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Asks for <paramref name="path"/>'s report, answered by a <see cref="LoaderInspected"/>. <paramref name="fresh"/> reads the
    /// board again even when it was read already — a new search, or a board that may have been freed or rewritten since.
    /// </summary>
    public void Request(string serial, string path, bool fresh)
    {
        if (_reading.Contains(path))
        {
            if (fresh)
            {
                _readAgain.Add(path);
            }

            return;
        }

        if (!fresh && _reports.TryGetValue(path, out var known))
        {
            inbox.Post(new LoaderInspected(serial, path, known));
            return;
        }

        _reading.Add(path);
        _ = Task.Run(() => ReadAsync(serial, path));
    }

    /// <summary>A read came back. False when it is to be ignored: the loader left meanwhile, or it is being read again.</summary>
    public bool OnInspected(LoaderInspected inspected, bool loaderPresent)
    {
        _reading.Remove(inspected.Path);
        if (!loaderPresent)
        {
            _readAgain.Remove(inspected.Path);
            return false;
        }

        _reports[inspected.Path] = inspected.Report;
        if (_readAgain.Remove(inspected.Path))
        {
            Request(inspected.Serial, inspected.Path, fresh: true);
            return false;
        }

        return true;
    }

    /// <summary>The loader left, or is about to be written: what was read of it no longer holds.</summary>
    public void Forget(string path)
    {
        _reports.Remove(path);
        _readAgain.Remove(path);
    }

    private async Task ReadAsync(string serial, string path)
    {
        LoaderReport report;
        try
        {
            await using var loader = await opener.OpenAsync(path, CancellationToken.None);
            var info = await loader.GetChipInfoAsync(CancellationToken.None);
            var image = await PodImageProbe.ReadAsync(loader, CancellationToken.None);
            report = new LoaderReport(info.FlashSizeBytes, image, InUse: false);
            logger.LogInformation("Board {Serial} in its loader: {Flash} bytes of flash, {Image}", serial, info.FlashSizeBytes,
                image is { } held ? $"Auris image {held.ProgramVersion ?? "(no version)"}" : "no Auris image");
        }
        catch (IOException ex)
        {
            logger.LogInformation("Board {Serial} in its loader could not be read, in use: {Error}", serial, ex.Message);
            report = new LoaderReport(null, null, InUse: true);
        }
        catch (Exception ex)
        {
            // Anything else is a bug, but the read must still come back, or this loader would never be read again.
            logger.LogWarning(ex, "Board {Serial} in its loader could not be read", serial);
            report = new LoaderReport(null, null, InUse: true);
        }

        inbox.Post(new LoaderInspected(serial, path, report));
    }
}
