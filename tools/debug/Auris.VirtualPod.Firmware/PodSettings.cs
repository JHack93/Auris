namespace Auris.VirtualPod.Firmware;

/// <summary><c>pod_settings_values_t</c>: the Pod-owned, persisted settings (docs/pod/09-runtime-tunables.md §9.1).</summary>
public sealed record PodSettingsValues
{
    public const int PercentMax = 100;
    public const int IdleTimeoutMaxS = 3600;

    public byte Brightness { get; init; } = 80;

    /// <summary>A percentage OF <see cref="Brightness"/>, applied after <see cref="IdleDimTimeoutS"/>.</summary>
    public byte DimBrightness { get; init; } = 50;

    /// <summary>0 disables dimming.</summary>
    public ushort IdleDimTimeoutS { get; init; } = 30;

    /// <summary>Quarter-turns clockwise, 0..3.</summary>
    public byte Orientation { get; init; }

    public byte LanguageId { get; init; }

    public byte ThemeId { get; init; }

    /// <summary>Touch lock: the volume arc's hold time, ms; 0 means the arc is not locked (docs/pod/05-touch-interaction.md §5.5).</summary>
    public ushort SliderHoldMs { get; init; }

    /// <summary>Touch lock: the mute's hold time, ms; 0 means the mute is not locked.</summary>
    public ushort MuteHoldMs { get; init; }

    /// <summary>Touch lock on. The two hold times are kept while it is off.</summary>
    public bool TouchLockOn { get; init; }

    /// <summary><c>POD_TOUCH_HOLD_STEPS_MS</c>: the hold times offered, 0 ("Off") first.</summary>
    public static readonly IReadOnlyList<ushort> HoldStepsMs = [0, 200, 400, 600, 1000, 1500];

    /// <summary><c>POD_TOUCH_HOLD_DEFAULT_MS</c>: both times, when the lock is turned on with neither control locked.</summary>
    public const ushort HoldDefaultMs = 600;

    public static readonly PodSettingsValues Defaults = new();
}

/// <summary>
/// src/Auris.Pod/src/pod_settings.c: RAM is truth, flash the durable backup. Setters clamp and mark the set dirty only on
/// a real change; Core 1 asks for a commit when the settings panel closes and Core 0 performs it.
/// </summary>
public sealed class PodSettings
{
    private readonly Lock _gate = new();
    private PodSettingsValues _values;
    private bool _dirty;
    private bool _commitRequested;

    public PodSettings(Board.IPodFlash flash)
    {
        Flash = flash;
        _values = Sanitize(flash.Load() ?? PodSettingsValues.Defaults);
    }

    public Board.IPodFlash Flash { get; }

    /// <summary>Raised after a successful commit, on Core 0.</summary>
    public event Action<PodSettingsValues>? Committed;

    /// <summary>Raised on every adopted change, on the core that made it.</summary>
    public event Action<PodSettingsValues>? Changed;

    public PodSettingsValues Values
    {
        get
        {
            lock (_gate)
            {
                return _values;
            }
        }
    }

    public bool Dirty
    {
        get
        {
            lock (_gate)
            {
                return _dirty;
            }
        }
    }

    public byte SetBrightness(int value) => Set(v => v with { Brightness = ClampPercent(value) }).Brightness;

    public byte SetDimBrightness(int value) => Set(v => v with { DimBrightness = ClampPercent(value) }).DimBrightness;

    public ushort SetIdleDimTimeoutS(int value) =>
        Set(v => v with { IdleDimTimeoutS = (ushort)Math.Clamp(value, 0, PodSettingsValues.IdleTimeoutMaxS) }).IdleDimTimeoutS;

    public byte SetOrientation(int value) => Set(v => v with { Orientation = (byte)(((value % 4) + 4) % 4) }).Orientation;

    /// <summary>An unknown id falls back to English rather than a neighbouring entry (<c>i18n_set_language</c>).</summary>
    public byte SetLanguageId(int value) =>
        Set(v => v with { LanguageId = PodLanguages.IsKnown(value) ? (byte)value : PodLanguages.English }).LanguageId;

    public byte SetThemeId(int value) => Set(v => v with { ThemeId = (byte)Math.Clamp(value, 0, byte.MaxValue) }).ThemeId;

    /// <summary><c>pod_settings_set_slider_hold_ms</c>: snaps to a step; both times at 0 turn the lock off.</summary>
    public ushort SetSliderHoldMs(int value) =>
        Set(v => SettleTouchLock(v with { SliderHoldMs = SnapHoldMs(value) })).SliderHoldMs;

    /// <summary><c>pod_settings_set_mute_hold_ms</c>.</summary>
    public ushort SetMuteHoldMs(int value) =>
        Set(v => SettleTouchLock(v with { MuteHoldMs = SnapHoldMs(value) })).MuteHoldMs;

    /// <summary><c>pod_settings_set_touch_lock_on</c>: turning it on with neither control locked sets both to the default.</summary>
    public bool SetTouchLockOn(bool on) => Set(v =>
        on && v.SliderHoldMs == 0 && v.MuteHoldMs == 0
            ? v with { TouchLockOn = true, SliderHoldMs = PodSettingsValues.HoldDefaultMs, MuteHoldMs = PodSettingsValues.HoldDefaultMs }
            : v with { TouchLockOn = on }).TouchLockOn;

    /// <summary><c>pod_settings_slider_hold_ms</c>: what the arc obeys, 0 when the lock is off.</summary>
    public ushort SliderHoldInForceMs
    {
        get
        {
            var v = Values;
            return v.TouchLockOn ? v.SliderHoldMs : (ushort)0;
        }
    }

    /// <summary><c>pod_settings_mute_hold_ms</c>.</summary>
    public ushort MuteHoldInForceMs
    {
        get
        {
            var v = Values;
            return v.TouchLockOn ? v.MuteHoldMs : (ushort)0;
        }
    }

    /// <summary>The <c>__sev()</c> that follows a commit request: wakes Core 0.</summary>
    public event Action? CommitRequested;

    /// <summary>Core 1 (<c>pod_settings_request_commit</c>): coalescing; Core 0 services it on its next wake.</summary>
    public void RequestCommit()
    {
        lock (_gate)
        {
            _commitRequested = true;
        }

        CommitRequested?.Invoke();
    }

    /// <summary>Core 0 (<c>pod_settings_service_commit_request</c>).</summary>
    public void ServiceCommitRequest()
    {
        PodSettingsValues snapshot;
        lock (_gate)
        {
            if (!_commitRequested)
            {
                return;
            }

            _commitRequested = false;
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            snapshot = _values;
        }

        Flash.Save(snapshot);
        Committed?.Invoke(snapshot);
    }

    private PodSettingsValues Set(Func<PodSettingsValues, PodSettingsValues> change)
    {
        PodSettingsValues adopted;
        lock (_gate)
        {
            adopted = change(_values);
            if (adopted == _values)
            {
                return adopted;
            }

            _values = adopted;
            _dirty = true;
        }

        Changed?.Invoke(adopted);
        return adopted;
    }

    private static byte ClampPercent(int value) => (byte)Math.Clamp(value, 0, PodSettingsValues.PercentMax);

    /// <summary><c>snap_hold_ms</c>: the nearest step, the lower one on a tie.</summary>
    private static ushort SnapHoldMs(int value)
    {
        var best = PodSettingsValues.HoldStepsMs[0];
        foreach (var step in PodSettingsValues.HoldStepsMs)
        {
            if (Math.Abs(step - value) < Math.Abs(best - value))
            {
                best = step;
            }
        }

        return best;
    }

    /// <summary><c>settle_touch_lock</c>: with neither control locked, the lock goes off by itself.</summary>
    private static PodSettingsValues SettleTouchLock(PodSettingsValues v) =>
        v.TouchLockOn && v.SliderHoldMs == 0 && v.MuteHoldMs == 0 ? v with { TouchLockOn = false } : v;

    private static PodSettingsValues Sanitize(PodSettingsValues v) => SettleTouchLock(v with
    {
        Brightness = Math.Min(v.Brightness, (byte)PodSettingsValues.PercentMax),
        DimBrightness = Math.Min(v.DimBrightness, (byte)PodSettingsValues.PercentMax),
        IdleDimTimeoutS = Math.Min(v.IdleDimTimeoutS, (ushort)PodSettingsValues.IdleTimeoutMaxS),
        Orientation = (byte)(v.Orientation % 4),
        LanguageId = PodLanguages.IsKnown(v.LanguageId) ? v.LanguageId : PodLanguages.English,
        SliderHoldMs = SnapHoldMs(v.SliderHoldMs),
        MuteHoldMs = SnapHoldMs(v.MuteHoldMs),
    });
}

/// <summary>src/Auris.Pod/src/ui/i18n.c's catalogue: stable ids, never positions.</summary>
public static class PodLanguages
{
    public const byte English = 0;
    public const byte Italian = 1;

    public static readonly IReadOnlyList<(byte Id, string Name)> All = [(English, "English"), (Italian, "Italiano")];

    public static bool IsKnown(int id) => All.Any(l => l.Id == id);
}
