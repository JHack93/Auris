using System.Text.Json;
using System.Text.Json.Serialization;

namespace Auris.Contracts.Pipe;

/// <summary>
/// Shape of the single Auris Service named pipe (root CLAUDE.md §5.2, src/Auris.Service/CLAUDE.md §5).
/// Newline-delimited; in JSON mode every line is one envelope discriminated by <c>type</c>.
/// </summary>
public static class PipeProtocol
{
    public const string DefaultPipeName = "Auris.Service";

    /// <summary>Upper bound for a single inbound line, in bytes (src/Auris.Service/CLAUDE.md §10.4).</summary>
    public const int MaxLineBytes = 8192;

    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

public static class PipeMessageTypes
{
    public const string Request = "request";
    public const string Response = "response";
    public const string Event = "event";
}

public enum PipeOutputMode
{
    Text,
    Json,
}

public enum CommandStatus
{
    Ok,
    InvalidArguments,
    UnknownCommand,
    NotFound,
    Conflict,
    Unauthorized,
    Initializing,
    ShuttingDown,
    Failed,
}

/// <summary>JSON-mode request. <see cref="Command"/> uses the same verb-first syntax as text mode.</summary>
public sealed record PipeRequest(string? Id, string Command)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Request;
}

public sealed record PipeResponse(string? Id, CommandStatus Status, string? Message, object? Data)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Response;
}

public sealed record PipeEvent(string Event, object? Data)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Event;
}

public static class PipeEventNames
{
    public const string ServiceStatusChanged = "service-status-changed";
    public const string ServiceStopping = "service-stopping";
    public const string PodChanged = "pod-changed";
    public const string PodRemoved = "pod-removed";
    public const string AudioChanged = "audio-changed";
    public const string AudioRemoved = "audio-removed";
    public const string SettingChanged = "setting-changed";
}
