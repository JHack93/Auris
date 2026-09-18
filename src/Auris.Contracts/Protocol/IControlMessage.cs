namespace Auris.Contracts.Protocol;

/// <summary>Implemented by every control-channel message struct (generated into ControlMessages.g.cs).</summary>
public interface IControlMessage
{
    static abstract ControlMessageId Id { get; }

    /// <summary>Payload bytes after the header — explicit, because an empty C# struct still has a size of 1.</summary>
    static abstract int PayloadSize { get; }
}
