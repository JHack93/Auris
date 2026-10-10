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

    private static PodSettingsValues Sanitize(PodSettingsValues v) => v with
    {
        Brightness = Math.Min(v.Brightness, (byte)PodSettingsValues.PercentMax),
        DimBrightness = Math.Min(v.DimBrightness, (byte)PodSettingsValues.PercentMax),
        IdleDimTimeoutS = Math.Min(v.IdleDimTimeoutS, (ushort)PodSettingsValues.IdleTimeoutMaxS),
        Orientation = (byte)(v.Orientation % 4),
        LanguageId = PodLanguages.IsKnown(v.LanguageId) ? v.LanguageId : PodLanguages.English,
    };
}

/// <summary>src/Auris.Pod/src/ui/i18n.c's catalogue: stable ids, never positions.</summary>
public static class PodLanguages
{
    public const byte English = 0;
    public const byte Italian = 1;

    public static readonly IReadOnlyList<(byte Id, string Name)> All = [(English, "English"), (Italian, "Italiano")];

    public static bool IsKnown(int id) => All.Any(l => l.Id == id);
}
