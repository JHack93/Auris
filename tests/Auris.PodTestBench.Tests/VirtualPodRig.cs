using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Auris.Contracts.Protocol;
using Auris.PodTestBench.Suite;
using Auris.PodTestBench.Transport;
using Auris.VirtualPod;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.PodTestBench.Tests;

/// <summary>
/// A bench attached to an in-process Virtual Pod over a real debug pipe, in real time: the bench hosts the pipe Service
/// would, and the emulator connects to it. Also the Pod-side probe and the simulated finger the suite asks for.
/// </summary>
public sealed class VirtualPodRig : IAsyncLifetime, IPodProbe, IPodHand
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions MirrorJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _base = $"Auris.PodTestBench.Test.{Guid.NewGuid():N}";
    private DebugPipeHost? _host;

    public PodBench Bench { get; } = new();

    public VirtualPodDevice Pod { get; private set; } = null!; // set in InitializeAsync, before any test runs

    public event Action? Changed
    {
        add => Pod.Changed += value;
        remove => Pod.Changed -= value;
    }

    public async Task InitializeAsync()
    {
        _host = new DebugPipeHost(_base);
        var accept = _host.AcceptAsync(CancellationToken.None);

        var identity = PodIdentityInfo.Default("VPOD-BENCH");
        Pod = new VirtualPodDevice(identity, new PodIdentity(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, identity.Serial), _base, new RamPodFlash(), new TraceHub(null));
        Pod.PowerOn();

        await Bench.AttachAsync(await accept.WaitAsync(Timeout));
    }

    public async Task DisposeAsync()
    {
        await Bench.DisposeAsync();
        await Pod.DisposeAsync();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    /// <summary>The firmware's mirror (<c>pod_render_state_event_t</c>), the paths <see cref="IPodProbe"/> documents.</summary>
    public JsonObject Read() =>
        Pod.Firmware?.RenderMailbox.Read() is { } mirror
            ? JsonSerializer.SerializeToNode(mirror, MirrorJson)!.AsObject()
            : new JsonObject();

    public async Task DragVolumeAsync(int fromPercent, int toPercent, int durationMs)
    {
        var firmware = Pod.Firmware ?? throw new BenchException("the Virtual Pod is not running");
        foreach (var step in Gestures.ArcDrag(fromPercent, toPercent, durationMs, firmware.Core1.Input.ReadPeriodMs, firmware.Settings.Values.Orientation))
        {
            if (step.DelayMs > 0)
            {
                await Task.Delay(step.DelayMs);
            }

            Pod.Touch(new TouchSample(step.X, step.Y, step.Pressed, Pod.NowMs));
        }
    }
}
