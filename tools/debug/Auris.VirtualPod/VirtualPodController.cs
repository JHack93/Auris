using System.Globalization;
using System.Text.Json.Nodes;
using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Core1;

namespace Auris.VirtualPod;

/// <summary>The outcome of one command: a JSON result, or an error message.</summary>
public sealed record CommandResult(bool Ok, JsonNode? Result = null, string? Error = null)
{
    public static CommandResult Success(JsonNode? result = null) => new(true, result);

    public static CommandResult Failure(string error) => new(false, null, error);
}

/// <summary>
/// The command surface onto one Virtual Pod (docs/service/09-debug-bridge.md §9.3), shared by the console, the control pipe
/// and anything built on it. Touch commands become touch samples on the physical panel and run the firmware's own input
/// path; bus commands act on the emulated cable and host; nothing here writes the firmware's state directly.
/// </summary>
public sealed class VirtualPodController(VirtualPodDevice device, TraceHub trace, string? flashPath, string? tracePath)
{
    public static readonly IReadOnlyList<(string Usage, string Description)> Catalog =
    [
        ("state", "Everything: identity, bus, Core 0 mirror, diagnostics, screen, settings, tunables"),
        ("screen", "What the panel shows"),
        ("trace [n]", "The last n trace entries (default 50)"),
        ("wait <key=value>... [timeout=ms]", "Until every condition holds (keys: view volume muted panel page link sync controllable flags power connected bracket resync pending, or any state path)"),
        ("tap mute | tap status | tap <x> <y>", "A tap on the mute disc, the status view, or a panel point (466x466, physical)"),
        ("volume <percent>", "Press the arc at a value and lift"),
        ("drag-volume <from> <to> [ms]", "Press the arc at one value, drag to another, lift"),
        ("swipe <x1> <y1> <x2> <y2> [ms]", "A straight drag between two panel points"),
        ("press <x> <y> | move <x> <y> | release", "Raw touch, one sample at a time"),
        ("pull-settings", "Drag down from the mute disc: opens the settings panel"),
        ("panel <display|touch-lock|rotate|language|info|dev>", "Tap a button of the open settings panel"),
        ("hold-panel touch-lock", "Hold the touch lock button: opens its page"),
        ("lock-switch", "Tap the touch lock page's switch"),
        ("slider <brightness|idle-brightness|dim-after|lock-volume|lock-mute> <value>", "A Display or Touch lock page slider (dim-after: step 0-7; lock-*: step 0-5, 0 = Off)"),
        ("language <id>", "Pick a language on the Language page (0 English, 1 Italiano)"),
        ("devtools <bench|link|input|draw|system|record|freeze|reset>", "A button of the Dev Tools hub: open a page over it, start/stop Core 0's recording, freeze the pages, or reset the peaks"),
        ("back", "Swipe a settings page away"),
        ("close-panel", "Swipe the settings panel up"),
        ("unplug | plug | power-cycle", "Cable out (power off) / in (boot) / both"),
        ("disable | enable", "Device Manager: suspend and drop the handle / re-enumerate"),
        ("suspend | resume", "The PC sleeps / wakes: same session"),
        ("hold-tx <on|off>", "The host stops / resumes reading the Pod's Control IN: frames stay in flight"),
        ("hold-data <on|off>", "The host stops / resumes reading the Pod's Bulk IN: a reply's packet stays in flight"),
        ("raw <hex>", "Bytes straight onto the pipe, bypassing the firmware"),
        ("tunables", "The adopted tunables table (docs/pod/09-runtime-tunables.md §9)"),
        ("tunable <name> <value>", "Adopt one override on top of the current ones, as a TunablesSet would, without a transfer"),
        ("help", "This list"),
    ];

    private (int X, int Y) _lastPoint;

    public async Task<CommandResult> ExecuteAsync(string line, CancellationToken cancellationToken = default)
    {
        var parts = line.TrimStart('﻿').Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return CommandResult.Success();
        }

        var args = parts[1..];
        try
        {
            return parts[0].ToLowerInvariant() switch
            {
                "help" => CommandResult.Success(new JsonArray(Catalog.Select(c => (JsonNode)$"{c.Usage,-52} {c.Description}").ToArray())),
                "state" => CommandResult.Success(Snapshot.Take(device, flashPath, tracePath)),
                "screen" => CommandResult.Success(Snapshot.Take(device, flashPath, tracePath)["screen"]?.DeepClone()),
                "trace" => CommandResult.Success(Snapshot.Node(trace.Last(args.Length > 0 ? Int(args[0]) : 50))),
                "wait" => await WaitAsync(args, cancellationToken),

                "tap" => await TapAsync(args, cancellationToken),
                "volume" => await GestureAsync(Gestures.ArcTap(Int(args[0]), Orientation), cancellationToken),
                "drag-volume" => await GestureAsync(Gestures.ArcDrag(Int(args[0]), Int(args[1]), args.Length > 2 ? Int(args[2]) : 300, ReadPeriod, Orientation), cancellationToken),
                "swipe" => await GestureAsync(Gestures.Swipe((Int(args[0]), Int(args[1])), (Int(args[2]), Int(args[3])), args.Length > 4 ? Int(args[4]) : 200, ReadPeriod), cancellationToken),
                "press" => await GestureAsync([new Gestures.Step(Int(args[0]), Int(args[1]), true, 0)], cancellationToken),
                "move" => await GestureAsync([new Gestures.Step(Int(args[0]), Int(args[1]), true, 0)], cancellationToken),
                "release" => await GestureAsync([new Gestures.Step(0, 0, false, 0)], cancellationToken),
                "pull-settings" => await GestureAsync(Gestures.Swipe(Ui(PanelGeometry.Center, 150), Ui(PanelGeometry.Center, 400), 250, ReadPeriod), cancellationToken),
                "back" => await GestureAsync(Gestures.Swipe(Ui(130, PanelGeometry.Center), Ui(360, PanelGeometry.Center), 150, ReadPeriod), cancellationToken),
                "close-panel" => await GestureAsync(Gestures.Swipe(Ui(PanelGeometry.Center, 330), Ui(PanelGeometry.Center, 60), 150, ReadPeriod), cancellationToken),

                "panel" => await Core1Async(f => f.Core1.Panel.PressButton(args[0].ToLowerInvariant()), $"no '{args[0]}' button on an open panel", cancellationToken),
                "hold-panel" => await Core1Async(f => f.Core1.Panel.HoldButton(args[0].ToLowerInvariant()), $"no '{args[0]}' button to hold on an open panel", cancellationToken),
                "lock-switch" => await Core1Async(f => f.Core1.Panel.TapTouchLockSwitch(), "not on the Touch lock page", cancellationToken),
                "slider" => await Core1Async(f => f.Core1.Panel.SetSlider(args[0].ToLowerInvariant(), Int(args[1])), "no such slider on the open page", cancellationToken),
                "language" => await Core1Async(f => f.Core1.Panel.SelectLanguage((byte)Int(args[0])), "not on the Language page, or an unknown id", cancellationToken),
                "devtools" => await Core1Async(f => f.Core1.Panel.DevToolsAction(args[0].ToLowerInvariant()), "not on the Dev Tools hub, or an unknown button", cancellationToken),

                "unplug" => await BusAsync(() => device.PowerOffAsync()),
                "plug" => await BusAsync(() => { device.PowerOn(); return Task.CompletedTask; }),
                "power-cycle" => await BusAsync(device.PowerCycleAsync),
                "disable" => await BusAsync(device.Disable),
                "enable" => await BusAsync(device.Enable),
                "suspend" => await BusAsync(device.Suspend),
                "resume" => await BusAsync(device.Resume),
                "hold-tx" => await BusAsync(() => device.HoldTx(OnOff(args[0]))),
                "hold-data" => await BusAsync(() => device.HoldData(OnOff(args[0]))),
                "raw" => await RawAsync(args),

                "tunables" => CommandResult.Success(Snapshot.Take(device, flashPath, tracePath)["tunables"]?.DeepClone()),
                "tunable" => await SetTunableAsync(args[0].ToLowerInvariant(), long.Parse(args[1], CultureInfo.InvariantCulture), cancellationToken),

                _ => CommandResult.Failure($"unknown command '{parts[0]}' (try 'help')"),
            };
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException or OverflowException)
        {
            return CommandResult.Failure($"bad arguments for '{parts[0]}' (try 'help')");
        }
        catch (InvalidOperationException ex)
        {
            return CommandResult.Failure(ex.Message);
        }
    }

    private int Orientation => device.Firmware?.Settings.Values.Orientation ?? 0;

    private int ReadPeriod => device.Firmware?.Core1.Input.ReadPeriodMs ?? 5;

    private (int X, int Y) Ui(int x, int y) => PanelGeometry.ToPhysical((x, y), Orientation);

    private Task<CommandResult> TapAsync(string[] args, CancellationToken cancellationToken)
    {
        var point = args.Length switch
        {
            1 when args[0].Equals("mute", StringComparison.OrdinalIgnoreCase) || args[0].Equals("status", StringComparison.OrdinalIgnoreCase) =>
                Ui(PanelGeometry.Center, PanelGeometry.Center),
            2 => (Int(args[0]), Int(args[1])),
            _ => throw new FormatException(),
        };
        return GestureAsync(Gestures.Tap(point), cancellationToken);
    }

    /// <summary>Plays the samples in real time, then waits until both cores have acted on them.</summary>
    private async Task<CommandResult> GestureAsync(IReadOnlyList<Gestures.Step> steps, CancellationToken cancellationToken)
    {
        RequireRunning();
        foreach (var step in steps)
        {
            if (step.DelayMs > 0)
            {
                await Task.Delay(step.DelayMs, cancellationToken);
            }

            // A release carries the lift point; a bare "release" lifts where the finger last was.
            var point = step.Pressed || step.X != 0 || step.Y != 0 ? (step.X, step.Y) : _lastPoint;
            _lastPoint = point;
            device.Touch(new TouchSample(point.X, point.Y, step.Pressed, device.NowMs));
        }

        await SettleAsync(cancellationToken);
        return CommandResult.Success(Snapshot.Take(device, flashPath, tracePath)["screen"]?.DeepClone());
    }

    /// <summary>Core 1 has run everything queued so far, then Core 0 has polled twice — so intents are on the link.</summary>
    private async Task SettleAsync(CancellationToken cancellationToken)
    {
        var core1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        device.PostCore1(_ => core1.TrySetResult());
        await core1.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        for (var i = 0; i < 2; i++)
        {
            var core0 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            device.PostCore0(_ => core0.TrySetResult());
            await core0.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }

    private async Task<CommandResult> Core1Async(Func<PodFirmware, bool> action, string refusal, CancellationToken cancellationToken)
    {
        RequireRunning();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        device.PostCore1(f => done.TrySetResult(action(f)));
        if (!await done.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
        {
            return CommandResult.Failure(refusal);
        }

        await SettleAsync(cancellationToken);
        return CommandResult.Success(Snapshot.Take(device, flashPath, tracePath)["screen"]?.DeepClone());
    }

    private async Task<CommandResult> BusAsync(Action action) => await BusAsync(() =>
    {
        action();
        return Task.CompletedTask;
    });

    private async Task<CommandResult> BusAsync(Func<Task> action)
    {
        await action();
        if (device.Power == PodPower.Running)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            device.PostCore0(_ => done.TrySetResult());
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        return CommandResult.Success(Snapshot.Node(device.Bus));
    }

    private async Task<CommandResult> RawAsync(string[] args)
    {
        var hex = string.Concat(args).Replace("0x", "", StringComparison.OrdinalIgnoreCase).Replace(",", "");
        await device.SendRawAsync(Convert.FromHexString(hex));
        return CommandResult.Success();
    }

    /// <summary>
    /// Builds the set a TunablesSet would carry — every override already adopted, plus this one — and adopts it through the
    /// firmware's own <see cref="Firmware.Core0.TunableSet"/> on Core 0, so the clamp is the firmware's. No transfer runs.
    /// </summary>
    private async Task<CommandResult> SetTunableAsync(string name, long value, CancellationToken cancellationToken)
    {
        RequireRunning();
        if (TunableCatalog.All.FirstOrDefault(d => d.Name == name) is not { } definition)
        {
            return CommandResult.Failure($"unknown tunable '{name}' (see 'tunables')");
        }

        var adopted = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        device.PostCore0(f =>
        {
            var payload = new List<byte>();
            var entry = new byte[BulkCodec.EntryOverhead + 4];
            foreach (var d in TunableCatalog.All)
            {
                var v = d.Key == definition.Key ? value : f.TunableSet.Adopted[d.Key];
                if (d.Key == definition.Key || v != d.Default)
                {
                    payload.AddRange(entry.AsSpan(0, BulkCodec.WriteEntry(entry, (ushort)d.Key, d.Type, v)).ToArray());
                }
            }

            f.TunableSet.Apply(payload.ToArray());
            adopted.TrySetResult(f.TunableSet.Adopted[definition.Key]);
        });

        var result = await adopted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await SettleAsync(cancellationToken);
        return CommandResult.Success(new JsonObject { [name] = result });
    }

    /// <summary>Event-driven: re-evaluated on every change the device reports, never on a timer.</summary>
    private async Task<CommandResult> WaitAsync(string[] args, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var conditions = new List<(string Path, string Value)>();
        foreach (var arg in args)
        {
            var eq = arg.IndexOf('=');
            if (eq <= 0)
            {
                throw new FormatException();
            }

            var (key, value) = (arg[..eq], arg[(eq + 1)..]);
            if (key.Equals("timeout", StringComparison.OrdinalIgnoreCase))
            {
                timeout = TimeSpan.FromMilliseconds(Int(value));
                continue;
            }

            conditions.Add((Snapshot.Resolve(key), value));
        }

        if (conditions.Count == 0)
        {
            throw new FormatException();
        }

        var met = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dictionary<string, string> last = [];
        void Check()
        {
            last = Snapshot.Flatten(Snapshot.Take(device, flashPath, tracePath));
            if (conditions.All(c => last.TryGetValue(c.Path, out var actual) && actual.Equals(c.Value, StringComparison.OrdinalIgnoreCase)))
            {
                met.TrySetResult();
            }
        }

        device.Changed += Check;
        try
        {
            Check();
            await met.Task.WaitAsync(timeout, cancellationToken);
            return CommandResult.Success(Snapshot.Take(device, flashPath, tracePath));
        }
        catch (TimeoutException)
        {
            var actual = string.Join(", ", conditions.Select(c => $"{c.Path}={(last.TryGetValue(c.Path, out var v) ? v : "<no such path>")}"));
            return CommandResult.Failure($"timed out after {timeout.TotalMilliseconds:0} ms; now {actual}");
        }
        finally
        {
            device.Changed -= Check;
        }
    }

    private void RequireRunning()
    {
        if (device.Power != PodPower.Running)
        {
            throw new InvalidOperationException($"the Pod is {device.Power.ToString().ToLowerInvariant()}");
        }
    }

    private static int Int(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static bool OnOff(string text) => text.ToLowerInvariant() switch
    {
        "on" => true,
        "off" => false,
        _ => throw new FormatException(),
    };
}
