using System.Text.Json;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Board;

namespace Auris.VirtualPod;

/// <summary>The settings sector, kept in a JSON file so a Virtual Pod's settings survive a power cycle and a restart, as flash does.</summary>
public sealed class JsonFileFlash(string path, IPodTrace trace) : IPodFlash
{
    public string Path { get; } = path;

    public PodSettingsValues? Load()
    {
        try
        {
            return File.Exists(Path) ? JsonSerializer.Deserialize<PodSettingsValues>(File.ReadAllText(Path), Json.Options) : null;
        }
        catch (JsonException ex)
        {
            // A corrupt record reads as no record, as settings_store.c's CRC check makes it.
            trace.Write(TraceSource.Core0, "flash", $"settings record unreadable, defaults used: {ex.Message}");
            return null;
        }
    }

    public void Save(PodSettingsValues values)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        File.WriteAllText(Path, JsonSerializer.Serialize(values, Json.Options));
    }
}
