using System.Globalization;
using System.Reflection;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Commands;
using Auris.Service.Pairing;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Orchestration;

/// <summary>
/// Resolves a parsed command to its target — Device Registry, Pairing Manager, a specific AurisPair, or Settings
/// Manager — and performs the per-invocation elevation check (src/Auris.Service/CLAUDE.md §3.1, §10.2).
/// Runs inside the Orchestrator's loop; anything owned by another mailbox is forwarded with the reply slot,
/// never awaited here. The catalog is documented in src/Auris.Service/CLAUDE.md §15.4 and grows with it.
/// </summary>
public sealed class CommandRouter
{
    private readonly DeviceRegistry _registry;
    private readonly PairingManager _pairing;
    private readonly AssociationArbiter _arbiter;
    private readonly EventPublisher _publisher;
    private readonly ISettingsManager _settings;
    private readonly ILogger<CommandRouter> _logger;
    private readonly Dictionary<string, CommandDefinition> _commands;

    public CommandRouter(
        DeviceRegistry registry,
        PairingManager pairing,
        AssociationArbiter arbiter,
        EventPublisher publisher,
        ISettingsManager settings,
        ILogger<CommandRouter> logger)
    {
        _registry = registry;
        _pairing = pairing;
        _arbiter = arbiter;
        _publisher = publisher;
        _settings = settings;
        _logger = logger;

        _commands = new CommandDefinition[]
        {
            new("help", "help [--verb <verb>]", Help, AvailableWhileInitializing: true,
                Options: [CommandOptionDefinition.Text("verb")]),
            new("status", "status", Status, AvailableWhileInitializing: true),
            new("list-pods", "list-pods", ListPods),
            new("list-audio", "list-audio", ListAudio),
            new("pair", "pair --serial <serial> --endpoint <audio-id|endpoint-id>", PairAsync,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Text("endpoint", required: true)]),
            new("unpair", "unpair --serial <serial>", UnpairAsync,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("pair-status", "pair-status --serial <serial>", PairStatus,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("set-name", "set-name (--serial <serial> | --endpoint <audio-id|endpoint-id>) --name <name|\"\">", SetNameAsync,
                Options: [CommandOptionDefinition.Text("serial"), CommandOptionDefinition.Text("endpoint"), CommandOptionDefinition.Text("name", required: true)]),
            new("forget", "forget --serial <serial>", ForgetAsync,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("set-volume", "set-volume --serial <serial> --level <0-100>", SetVolume,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Range("level", 0, 100)]),
            new("set-mute", "set-mute --serial <serial> --state <on|off|toggle>", SetMute,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.OneOf("state", true, "on", "off", "toggle")]),
            new("get-setting", "get-setting [--key <key>]", GetSetting,
                Options: [CommandOptionDefinition.Text("key")]),
            new("set-setting", "set-setting --key <key> --value <value>", SetSetting,
                Options: [CommandOptionDefinition.Text("key", required: true), CommandOptionDefinition.Text("value", required: true)]),
            new("reset-setting", "reset-setting --key <key>", ResetSetting,
                Options: [CommandOptionDefinition.Text("key", required: true)]),
            new("force-resync", "force-resync --serial <serial>", ForceResync, Privileged: true,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
        }.ToDictionary(c => c.Verb, StringComparer.OrdinalIgnoreCase);

        // --output is reserved globally (§5) — the UI Pipe Session consumes and strips it before routing, so no
        // command may declare an option with that name.
        foreach (var definition in _commands.Values)
        {
            if (definition.Options.Any(o => o.Name.Equals("output", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Command '{definition.Verb}' must not declare a reserved '--output' option (src/Auris.Service/CLAUDE.md §5).");
            }
        }
    }

    public ServicePhase Phase { get; set; } = ServicePhase.Initializing;

    public async Task RouteAsync(CommandReceived message, CancellationToken cancellationToken)
    {
        var reply = message.Reply;
        if (!_commands.TryGetValue(message.Command.Verb, out var definition))
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.UnknownCommand, $"Unknown command '{message.Command.Verb}'. Try 'help'."));
            return;
        }

        if (Phase == ServicePhase.ShuttingDown)
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.ShuttingDown, "Auris Service is shutting down."));
            return;
        }

        if (Phase == ServicePhase.Initializing && !definition.AvailableWhileInitializing)
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.Initializing, "Auris Service is still initializing."));
            return;
        }

        if (definition.Privileged && !IsElevated(message.Caller))
        {
            _logger.LogWarning("Elevation denied for '{Verb}' from {Caller}", definition.Verb, message.Caller.Description);
            reply.TrySetResult(CommandResult.Error(CommandStatus.Unauthorized, $"'{definition.Verb}' requires an elevated (Administrator) session."));
            return;
        }

        if (!CommandOptionValidator.TryValidate(definition.Verb, message.Command, definition.Options, out var validationError))
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.InvalidArguments, validationError!));
            return;
        }

        _logger.LogDebug("Command '{Verb}' from {Caller}", definition.Verb, message.Caller.Description);
        var context = new CommandContext(message.Command, message.Caller, reply, cancellationToken);
        try
        {
            var result = await definition.Handler(context);
            if (result is not null)
            {
                reply.TrySetResult(result);
            }
        }
        catch (CommandArgumentException ex)
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.InvalidArguments, ex.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Command '{Verb}' failed", definition.Verb);
            reply.TrySetResult(CommandResult.Error(CommandStatus.Failed, ex.Message));
        }
    }

    public ServiceStatusInfo BuildStatus() =>
        new(
            Phase,
            typeof(CommandRouter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
            ProtocolInfo.Version,
            _registry.Pods.Count,
            _registry.Audios.Count,
            _pairing.Count);

    // ---------------------------------------------------------------- handlers

    private ValueTask<CommandResult?> Help(CommandContext ctx)
    {
        var verb = ctx.Command.Get("verb");
        if (verb is null)
        {
            return Done(CommandResult.Ok(_commands.Values.Select(ToInfo).ToArray()));
        }

        return Done(_commands.TryGetValue(verb, out var target)
            ? CommandResult.Ok(ToInfo(target))
            : CommandResult.Error(CommandStatus.NotFound, $"Unknown command '{verb}'."));
    }

    private static CommandInfo ToInfo(CommandDefinition c) =>
        new(c.Verb, c.Synopsis, c.Privileged, c.Options.Select(ToInfo).ToArray());

    private static CommandOptionInfo ToInfo(CommandOptionDefinition o) =>
        new(o.Name, o.Required, o.Type.ToString().ToLowerInvariant(), o.Choices, o.Min, o.Max);

    private ValueTask<CommandResult?> Status(CommandContext _) => Done(CommandResult.Ok(BuildStatus()));

    private ValueTask<CommandResult?> ListPods(CommandContext _) =>
        Done(CommandResult.Ok(_registry.Pods.OrderBy(p => p.Serial, StringComparer.Ordinal).Select(_registry.ToInfo).ToArray()));

    private ValueTask<CommandResult?> ListAudio(CommandContext _) =>
        Done(CommandResult.Ok(_registry.Audios
            .OrderBy(a => a.Flow)
            .ThenBy(a => a.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Id)
            .Select(_registry.ToInfo)
            .ToArray()));

    private async ValueTask<CommandResult?> PairAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error) || !TryGetAudio(ctx.Command.Require("endpoint"), out var audio, out error))
        {
            return error;
        }

        if (pod.PairedAudioId == audio.Id)
        {
            return CommandResult.Ok(_registry.ToInfo(pod), "Already paired.");
        }

        if (!_arbiter.TryApprove(pod, audio, out var rejection))
        {
            return CommandResult.Error(CommandStatus.Conflict, rejection!);
        }

        var previousAudio = pod.PairedAudioId;
        var pair = await _pairing.PairAsync(pod, audio);
        _pairing.RefreshAvailability(pod);
        await _publisher.FlushAsync(ctx.CancellationToken);

        _publisher.PodChanged(pod);
        _publisher.AudioChanged(audio);
        AnnounceAudio(previousAudio);
        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(_registry.ToInfo(pod), $"Paired {pair.Serial} with {audio.FriendlyName} ({pair.AudioId}).");
    }

    private async ValueTask<CommandResult?> UnpairAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        if (pod.PairedAudioId is not { } audioId)
        {
            return CommandResult.Ok(_registry.ToInfo(pod), "Pod was not paired.");
        }

        await _pairing.UnpairAsync(pod);
        _pairing.RefreshAvailability(pod);
        await _publisher.FlushAsync(ctx.CancellationToken);

        _publisher.PodChanged(pod);
        AnnounceAudio(audioId);
        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(_registry.ToInfo(pod));
    }

    private async ValueTask<CommandResult?> SetNameAsync(CommandContext ctx)
    {
        var name = ctx.Command.Require("name");
        var normalized = string.IsNullOrWhiteSpace(name) ? null : name.Trim();

        if (ctx.Command.Has("serial"))
        {
            if (!TryGetPod(ctx, out var pod, out var error))
            {
                return error;
            }

            pod.Name = normalized;
            _registry.IsDirty = true;
            await _publisher.FlushAsync(ctx.CancellationToken);
            _publisher.PodChanged(pod);
            _publisher.PruneAndAnnounce();
            return CommandResult.Ok(_registry.ToInfo(pod));
        }

        if (!TryGetAudio(ctx.Command.Require("endpoint"), out var audio, out var audioError))
        {
            return audioError;
        }

        audio.Name = normalized;
        _registry.IsDirty = true;
        foreach (var pairedPod in _registry.PodsPairedTo(audio.Id))
        {
            _pairing.RefreshAvailability(pairedPod); // a live paired Pod is sent the new AudioName (§16.4)
        }

        await _publisher.FlushAsync(ctx.CancellationToken);
        _publisher.AudioChanged(audio);
        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(_registry.ToInfo(audio));
    }

    /// <summary>§6.1/§6.2 "Removed": drops every saved attribute; the Pod vanishes once absent.</summary>
    private async ValueTask<CommandResult?> ForgetAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        var audioId = pod.PairedAudioId;
        await _pairing.UnpairAsync(pod);
        _pairing.RefreshAvailability(pod);
        pod.Name = null;
        _registry.IsDirty = true;
        await _publisher.FlushAsync(ctx.CancellationToken);

        AnnounceAudio(audioId);
        if (pod.IsPresent)
        {
            _publisher.PodChanged(pod);
        }

        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(message: $"Forgot Pod {pod.Serial}.");
    }

    private ValueTask<CommandResult?> SetVolume(CommandContext ctx)
    {
        // The router already validated --level as a number in [0, 100] against the command's schema.
        var level = double.Parse(ctx.Command.Require("level"), NumberStyles.Float, CultureInfo.InvariantCulture);
        return ForwardToPair(ctx, new PairCommand(PairCommandKind.SetVolume, Volume: (float)(level / 100.0)));
    }

    private ValueTask<CommandResult?> SetMute(CommandContext ctx)
    {
        // The router already validated --state as one of on/off/toggle against the command's schema.
        var command = ctx.Command.Require("state").ToLowerInvariant() switch
        {
            "on" => new PairCommand(PairCommandKind.SetMute, Muted: true),
            "off" => new PairCommand(PairCommandKind.SetMute, Muted: false),
            _ => new PairCommand(PairCommandKind.ToggleMute),
        };

        return ForwardToPair(ctx, command);
    }

    private ValueTask<CommandResult?> PairStatus(CommandContext ctx) =>
        ForwardToPair(ctx, new PairCommand(PairCommandKind.Query));

    private ValueTask<CommandResult?> ForceResync(CommandContext ctx) =>
        ForwardToPair(ctx, new PairCommand(PairCommandKind.ForceResync));

    private ValueTask<CommandResult?> GetSetting(CommandContext ctx) =>
        Forward(ctx, async () => CommandResult.Ok(await _settings.GetAsync(ctx.Command.Get("key"), ctx.CancellationToken)));

    private ValueTask<CommandResult?> SetSetting(CommandContext ctx)
    {
        var key = ctx.Command.Require("key");
        var value = ctx.Command.Require("value");

        if (!_settings.TryGetDefinition(key, out var definition))
        {
            return Done(CommandResult.Error(CommandStatus.NotFound, $"Unknown setting '{key}'."));
        }

        if (definition.RequiresElevation && !IsElevated(ctx.Caller))
        {
            return Done(CommandResult.Error(CommandStatus.Unauthorized, $"Setting '{key}' requires an elevated (Administrator) session."));
        }

        return Forward(ctx, async () =>
        {
            var info = await _settings.SetAsync(key, value, ctx.CancellationToken);
            _publisher.SettingChanged(info); // broadcaster is thread-safe; no registry access involved
            return CommandResult.Ok(info);
        });
    }

    private ValueTask<CommandResult?> ResetSetting(CommandContext ctx)
    {
        var key = ctx.Command.Require("key");

        if (!_settings.TryGetDefinition(key, out var definition))
        {
            return Done(CommandResult.Error(CommandStatus.NotFound, $"Unknown setting '{key}'."));
        }

        if (definition.RequiresElevation && !IsElevated(ctx.Caller))
        {
            return Done(CommandResult.Error(CommandStatus.Unauthorized, $"Setting '{key}' requires an elevated (Administrator) session."));
        }

        return Forward(ctx, async () =>
        {
            var info = await _settings.ResetAsync(key, ctx.CancellationToken);
            _publisher.SettingChanged(info);
            return CommandResult.Ok(info);
        });
    }

    // ---------------------------------------------------------------- helpers

    private ValueTask<CommandResult?> ForwardToPair(CommandContext ctx, PairCommand command)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        if (!_pairing.TryGet(pod.Serial, out var pair))
        {
            return Done(CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is not paired."));
        }

        pair.Submit(command, ctx.Reply); // the pair's own mailbox serializes it and completes the reply
        return Done(null);
    }

    /// <summary>Hands work owned by another mailbox off without blocking the hub.</summary>
    private ValueTask<CommandResult?> Forward(CommandContext ctx, Func<Task<CommandResult>> work)
    {
        _ = CompleteAsync();
        return Done(null);

        async Task CompleteAsync()
        {
            try
            {
                ctx.Reply.TrySetResult(await work());
            }
            catch (KeyNotFoundException ex)
            {
                ctx.Reply.TrySetResult(CommandResult.Error(CommandStatus.NotFound, ex.Message));
            }
            catch (ArgumentException ex)
            {
                ctx.Reply.TrySetResult(CommandResult.Error(CommandStatus.InvalidArguments, ex.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Forwarded command '{Verb}' failed", ctx.Command.Verb);
                ctx.Reply.TrySetResult(CommandResult.Error(CommandStatus.Failed, ex.Message));
            }
        }
    }

    private void AnnounceAudio(Guid? audioId)
    {
        if (audioId is { } id && _registry.TryGetAudio(id, out var audio))
        {
            _publisher.AudioChanged(audio);
        }
    }

    private bool TryGetPod(CommandContext ctx, out PodEntry pod, out CommandResult? error)
    {
        var serial = ctx.Command.Require("serial");
        if (_registry.TryGetPod(serial, out pod))
        {
            error = null;
            return true;
        }

        error = CommandResult.Error(CommandStatus.NotFound, $"Unknown Pod '{serial}'.");
        return false;
    }

    /// <summary>Accepts the Service audio ID, or the raw endpoint ID of a present audio entity (both shown by list-audio).</summary>
    private bool TryGetAudio(string reference, out AudioEntry audio, out CommandResult? error)
    {
        if (_registry.TryResolveAudio(reference, out audio))
        {
            error = null;
            return true;
        }

        error = CommandResult.Error(CommandStatus.NotFound, $"Unknown audio '{reference}'.");
        return false;
    }

    private bool IsElevated(ICommandCaller caller)
    {
        try
        {
            return caller.IsElevated();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Elevation check failed for {Caller}; treating as not elevated", caller.Description);
            return false;
        }
    }

    private static ValueTask<CommandResult?> Done(CommandResult? result) => ValueTask.FromResult(result);

    private sealed record CommandContext(
        ParsedCommand Command,
        ICommandCaller Caller,
        TaskCompletionSource<CommandResult> Reply,
        CancellationToken CancellationToken);

    private sealed record CommandDefinition(
        string Verb,
        string Synopsis,
        Func<CommandContext, ValueTask<CommandResult?>> Handler,
        bool Privileged = false,
        bool AvailableWhileInitializing = false,
        IReadOnlyList<CommandOptionDefinition>? Options = null)
    {
        public IReadOnlyList<CommandOptionDefinition> Options { get; } = Options ?? [];
    }
}
