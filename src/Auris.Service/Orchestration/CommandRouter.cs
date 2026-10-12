using System.Globalization;
using System.Reflection;
using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Commands;
using Auris.Service.Diagnostics;
using Auris.Service.Discovery;
using Auris.Service.Firmware;
using Auris.Service.Hosting;
using Auris.Service.Pairing;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Orchestration;

/// <summary>
/// Resolves a parsed command to its target — Device Registry, Pairing Manager, a specific AurisPair, or Settings
/// Manager (docs/service/03-macro-architecture.md §3.1). Runs inside the Orchestrator's loop; anything owned by another
/// mailbox is forwarded with the reply slot, never awaited here. The catalog is documented in
/// docs/service/15-implementation.md §15.4 and grows with it.
///
/// Nothing here checks the caller's privileges, by design (docs/service/18-release-variants.md §18.1): the developer-only commands are the ones inside
/// <c>#if AURIS_DEV_TOOLS</c>, and a normal release cannot run them because it does not contain them — <c>help</c>
/// is built from this same list, so it cannot even name one.
/// </summary>
public sealed class CommandRouter
{
    private readonly DeviceRegistry _registry;
    private readonly PairingManager _pairing;
    private readonly FirmwareUpdateManager _firmware;
    private readonly PodSetupManager _podSetup;
    private readonly ILoaderOpener _loaderOpener;
    private readonly AssociationArbiter _arbiter;
    private readonly EventPublisher _publisher;
    private readonly ISettingsManager _settings;
    private readonly ServiceDiagnostics _diagnostics;
    private readonly TraceSubscriptions _traceSubscriptions;
    private readonly IOrchestratorInbox _inbox;
    private readonly PodWatcher _podWatcher;
    private readonly AudioWatcher _audioWatcher;
    private readonly AurisPaths _paths;
    private readonly AurisOptions _options;
    private readonly ILogger<CommandRouter> _logger;
    private readonly Dictionary<string, CommandDefinition> _commands;

    public CommandRouter(
        DeviceRegistry registry,
        PairingManager pairing,
        FirmwareUpdateManager firmware,
        PodSetupManager podSetup,
        ILoaderOpener loaderOpener,
        AssociationArbiter arbiter,
        EventPublisher publisher,
        ISettingsManager settings,
        ServiceDiagnostics diagnostics,
        TraceSubscriptions traceSubscriptions,
        IOrchestratorInbox inbox,
        PodWatcher podWatcher,
        AudioWatcher audioWatcher,
        AurisPaths paths,
        IOptions<AurisOptions> options,
        ILogger<CommandRouter> logger)
    {
        _registry = registry;
        _pairing = pairing;
        _firmware = firmware;
        _podSetup = podSetup;
        _loaderOpener = loaderOpener;
        _arbiter = arbiter;
        _publisher = publisher;
        _settings = settings;
        _diagnostics = diagnostics;
        _traceSubscriptions = traceSubscriptions;
        _inbox = inbox;
        _podWatcher = podWatcher;
        _audioWatcher = audioWatcher;
        _paths = paths;
        _options = options.Value;
        _logger = logger;

        _commands = new CommandDefinition[]
        {
            new("help", "help [--verb <verb>]", Help, AvailableWhileInitializing: true,
                Options: [CommandOptionDefinition.Text("verb")]),
            new("status", "status", Status, AvailableWhileInitializing: true),
            // docs/service/21-pipe-surface-audit.md §21 diagnostics. All three are available while initializing on purpose: a service stuck in bootstrap is
            // exactly when one wants to know which discovery source is missing or what state.json did.
            new("health", "health", Health, AvailableWhileInitializing: true),
            new("describe-environment", "describe-environment", DescribeEnvironment, AvailableWhileInitializing: true),
            new("list-rejected", "list-rejected", ListRejected, AvailableWhileInitializing: true),
            new("re-enumerate", "re-enumerate [--pods] [--audio]", ReenumerateAsync,
                Options: [CommandOptionDefinition.Flag("pods"), CommandOptionDefinition.Flag("audio")]),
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
            new("reconnect-pod", "reconnect-pod --serial <serial>", ReconnectPod,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("update-firmware", "update-firmware --serial <serial> --path <uf2 file> --version <x.y.z>", UpdateFirmware,
                Options:
                [
                    CommandOptionDefinition.Text("serial", required: true),
                    CommandOptionDefinition.Text("path", required: true),
                    CommandOptionDefinition.Text("version", required: true),
                ]),
            new("cancel-firmware-update", "cancel-firmware-update --serial <serial>", CancelFirmwareUpdate,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("list-firmware-updates", "list-firmware-updates", ctx => Done(CommandResult.Ok(_firmware.Running()))),
            // docs/root/05-interoperability.md §5.8: Pod setup, session-scoped to the connection that started detection.
            new("start-pod-detection", "start-pod-detection", ctx => Done(_podSetup.Start(ctx.Caller.Id))),
            new("stop-pod-detection", "stop-pod-detection", ctx => Done(_podSetup.Stop(ctx.Caller.Id))),
            new("setup-pod", "setup-pod --serial <serial> --path <uf2 file> --version <x.y.z>", SetupPod,
                Options:
                [
                    CommandOptionDefinition.Text("serial", required: true),
                    CommandOptionDefinition.Text("path", required: true),
                    CommandOptionDefinition.Text("version", required: true),
                ]),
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
#if AURIS_DEV_TOOLS
            // --- developer surface (docs/service/18-release-variants.md §18.1): present only in Debug and Dev-Release builds ---
            new("force-resync", "force-resync --serial <serial>", ForceResync,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("inject-volume", "inject-volume --serial <serial> --level <0-100>", InjectVolume,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Range("level", 0, 100)]),
            new("inject-mute", "inject-mute --serial <serial> --state <on|off>", InjectMute,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.OneOf("state", true, "on", "off")]),
            new("get-pod-tunable", "get-pod-tunable --serial <serial> [--key <key>]", GetPodTunable,
                Options: [CommandOptionDefinition.Text("serial", required: true), CommandOptionDefinition.Text("key")]),
            // The range of --value depends on --key, so the declared bound is only the widest one any tunable allows; the
            // handler checks the key's own (the contract's, docs/root/05-interoperability.md §5.4).
            new("set-pod-tunable", "set-pod-tunable --serial <serial> --key <key> --value <n>", SetPodTunableAsync,
                Options:
                [
                    CommandOptionDefinition.Text("serial", required: true),
                    CommandOptionDefinition.OneOf("key", true, PodTunableNames.All),
                    CommandOptionDefinition.Range("value", TunableCatalog.All.Min(d => d.Min), TunableCatalog.All.Max(d => d.Max)),
                ]),
            new("reset-pod-tunable", "reset-pod-tunable --serial <serial> [--key <key>]", ResetPodTunableAsync,
                Options:
                [
                    CommandOptionDefinition.Text("serial", required: true),
                    CommandOptionDefinition.OneOf("key", false, PodTunableNames.All),
                ]),
            new("drop-pod", "drop-pod --serial <serial>", DropPod,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            // docs/service/23-pod-firmware-update.md §23: firmware-update diagnostics. enter-loader leaves the Pod in its loader with no update running (a known
            // Pod there is offered an update, §23.4); inspect-loader reads what an update would decide, writing nothing.
            new("enter-loader", "enter-loader --serial <serial>", EnterLoader,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("inspect-loader", "inspect-loader --serial <serial>", InspectLoaderAsync,
                Options: [CommandOptionDefinition.Text("serial", required: true)]),
            new("save-now", "save-now", SaveNowAsync),
            new("reload-state", "reload-state", ReloadState),
            new("trace", "trace (--serial <serial> | --all) [--level <off|semantic|frames>]", Trace,
                Options:
                [
                    CommandOptionDefinition.Text("serial"),
                    CommandOptionDefinition.Flag("all"),
                    CommandOptionDefinition.OneOf("level", false, "off", "semantic", "frames"),
                ]),
#endif
        }.ToDictionary(c => c.Verb, StringComparer.OrdinalIgnoreCase);

        // --output is reserved globally (docs/service/05-command-surface.md §5) — the UI Pipe Session consumes and strips it before routing, so no
        // command may declare an option with that name.
        foreach (var definition in _commands.Values)
        {
            if (definition.Options.Any(o => o.Name.Equals("output", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Command '{definition.Verb}' must not declare a reserved '--output' option (docs/service/05-command-surface.md §5).");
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
        new(c.Verb, c.Synopsis, c.Options.Select(ToInfo).ToArray());

    private static CommandOptionInfo ToInfo(CommandOptionDefinition o) =>
        new(o.Name, o.Required, o.Type.ToString().ToLowerInvariant(), o.Choices, o.Min, o.Max);

    private ValueTask<CommandResult?> Status(CommandContext _) => Done(CommandResult.Ok(BuildStatus()));

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: what <c>status</c> deliberately does not say. A discovery source that failed to start is logged once and
    /// then never mentioned again, so the service reports <c>ready</c> with USB or Core Audio dead; a quarantined
    /// <c>state.json</c> is indistinguishable from a fresh install. Both are answerable here.
    /// </summary>
    private ValueTask<CommandResult?> Health(CommandContext _) =>
        Done(CommandResult.Ok(new HealthInfo(
            _diagnostics.Sources(),
            LogFileSinkBinder.EventLogSourceRegistered,
            _diagnostics.Persistence(File.Exists(_paths.StateFile), _registry.IsDirty))));

    private ValueTask<CommandResult?> DescribeEnvironment(CommandContext _) =>
        Done(CommandResult.Ok(new EnvironmentInfo(
            BuildVariant.Name,
            BuildVariant.DevToolsAvailable,
            BuildVariant.DebugBridgeCompiledIn,
            // A Release binary has no bridge whatever the setting says (docs/service/18-release-variants.md §18.3), so reporting the raw setting would be a lie.
            BuildVariant.DebugBridgeCompiledIn && _options.DebugBridge.Enabled,
            _options.Pipe.Name,
            _paths.Root,
            _paths.StateFile,
            _paths.SettingsFile,
            _paths.LogsDirectory,
            _options.Pod.UsbEnabled,
            _options.Audio.CoreAudioEnabled,
            _options.Simulation.Enabled)));

    private ValueTask<CommandResult?> ListRejected(CommandContext _) =>
        Done(CommandResult.Ok(_diagnostics.RejectedDevices()));

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: re-runs the docs/root/05-interoperability.md §5.5 bootstrap pass on demand. This is not the polling root CLAUDE.md §4.1 forbids — it happens
    /// because someone asked, not on a timer — and it is the only cure short of restarting the service for a discovery
    /// source that died or a notification that was missed.
    ///
    /// Forwarded rather than awaited on the hub: each source's re-enumeration completes when *its own* loop has
    /// processed it, and the arrivals it reports come back through this same mailbox.
    /// </summary>
    private ValueTask<CommandResult?> ReenumerateAsync(CommandContext ctx)
    {
        // Neither flag means both, which is what someone typing it after a Pod failed to appear almost always wants.
        var pods = ctx.Command.Has("pods");
        var audio = ctx.Command.Has("audio");
        if (!pods && !audio)
        {
            pods = audio = true;
        }

        return Forward(ctx, async () =>
        {
            var results = new List<ReenumerateResultInfo>();
            if (pods)
            {
                results.AddRange(await _podWatcher.ReenumerateAsync(ctx.CancellationToken));
            }

            if (audio)
            {
                results.AddRange(await _audioWatcher.ReenumerateAsync(ctx.CancellationToken));
            }

            var restarted = results.Count(r => r.Outcome == ReenumerateOutcome.Restarted);
            var failed = results.Count(r => r.Outcome == ReenumerateOutcome.Failed);
            var message = restarted > 0 || failed > 0
                ? $"Re-enumerated {results.Count} source(s); {restarted} restarted, {failed} failed."
                : $"Re-enumerated {results.Count} source(s).";
            return CommandResult.Ok(results.ToArray(), message);
        });
    }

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
        _pairing.NoteCommand(pod.Serial, "pair", $"re-pointed to audio {audio.Id}; this pair is being replaced");
        var pair = await _pairing.PairAsync(pod, audio);
        _pairing.NoteCommand(pod.Serial, "pair", $"audio {audio.Id}");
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

        _pairing.NoteCommand(pod.Serial, "unpair", "this pair is being destroyed");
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
            _pairing.SendPodName(pod); // a live Pod shows the new name at once (docs/service/16-pod-protocol.md §16.7)
            await _publisher.FlushAsync(ctx.CancellationToken);
            _publisher.PodChanged(pod);
            _publisher.PruneAndAnnounce();
            return CommandResult.Ok(_registry.ToInfo(pod));
        }

        // Exactly one target, named plainly: --serial and --endpoint are each optional on their own, so neither the
        // declared schema nor Require's "missing --endpoint" says what is actually wrong when both are absent (docs/service/21-pipe-surface-audit.md §21).
        if (!ctx.Command.Has("endpoint"))
        {
            return CommandResult.Error(CommandStatus.InvalidArguments,
                "set-name needs exactly one target: --serial <serial> for a Pod, or --endpoint <audio-id|endpoint-id> for an audio endpoint.");
        }

        if (!TryGetAudio(ctx.Command.Require("endpoint"), out var audio, out var audioError))
        {
            return audioError;
        }

        audio.Name = normalized;
        _registry.IsDirty = true;
        foreach (var pairedPod in _registry.PodsPairedTo(audio.Id))
        {
            _pairing.NoteCommand(pairedPod.Serial, "set-name", normalized is null ? "name cleared" : $"name \"{normalized}\"");
            _pairing.RefreshAvailability(pairedPod); // a live paired Pod is sent the new AudioName (docs/service/16-pod-protocol.md §16.4)
        }

        await _publisher.FlushAsync(ctx.CancellationToken);
        _publisher.AudioChanged(audio);
        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(_registry.ToInfo(audio));
    }

    /// <summary>docs/service/06-entity-lifecycle.md §6.1/§6.2 "Removed": drops every saved attribute; the Pod vanishes once absent.</summary>
    private async ValueTask<CommandResult?> ForgetAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        var audioId = pod.PairedAudioId;
        _pairing.NoteCommand(pod.Serial, "forget", "this pair is being destroyed");
        await _pairing.UnpairAsync(pod);
        _pairing.RefreshAvailability(pod);
        pod.Name = null;
        _pairing.SendPodName(pod); // the Pod falls back to its default name (docs/service/16-pod-protocol.md §16.7)
        pod.Tunables = null; // "every saved attribute" includes a per-Pod override (docs/service/19-per-pod-overrides.md §19)
        // docs/service/06-entity-lifecycle.md §6.1: the file loses the Pod now; a connected one stays in memory until it leaves, and only a new connection saves it again.
        pod.IsRegistered = false;
        pod.AwaitsRegistration = false;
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

    /// <summary>
    /// docs/service/14-open-items.md §14's "Pod that wrongly concluded Service is gone": the Pod leaves that state only on a fresh HandshakeRequest,
    /// and Service sends one per transport, so a Pod that false-positives stays silent while this side sees a healthy
    /// link. Nothing here can notice that without polling (root CLAUDE.md §4.1), so the user asks — typically after seeing "no
    /// service" on the Pod while Nexus says connected. Normal release: it is a recovery a user needs, not a dev tool.
    /// </summary>
    private ValueTask<CommandResult?> ReconnectPod(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        if (!pod.IsPresent)
        {
            return Done(CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is not connected."));
        }

        if (pod.SessionState == PodSessionState.Handshaking)
        {
            return Done(CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is already handshaking."));
        }

        // Ahead of the restart, so the trace shows the cause before the suspension it brings (docs/service/20-trace-stream.md §20.1).
        _pairing.NoteCommand(pod.Serial, "reconnect-pod", "the Pod's session is being restarted");
        if (!pod.Link.RestartHandshake())
        {
            return Done(CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} has no live transport to reconnect over."));
        }

        return Done(CommandResult.Ok(_registry.ToInfo(pod), $"Restarted the handshake with Pod {pod.Serial}; it reconnects when the Pod answers."));
    }

    /// <summary>
    /// docs/service/23-pod-firmware-update.md §23.1: checks the staged image first (docs/service/23-pod-firmware-update.md §23.5) — a bad one is refused here and the Pod is never touched — then hands
    /// it to Firmware Update Manager and answers at once. The update reports itself from there on, as
    /// <c>firmware-update-changed</c> events and the Pod's status. Normal release: it is how a user updates a Pod.
    /// </summary>
    private ValueTask<CommandResult?> UpdateFirmware(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        if (!pod.IsPresent && !pod.IsPersisted && !pod.InLoader)
        {
            return Done(CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is not connected and not saved, so there is no Pod to update."));
        }

        FirmwareImage image;
        try
        {
            image = FirmwareImage.Load(ctx.Command.Require("path"), ctx.Command.Require("version"));
        }
        catch (FirmwareImageException ex)
        {
            return Done(CommandResult.Error(CommandStatus.InvalidArguments, ex.Message));
        }

        _pairing.NoteCommand(pod.Serial, "update-firmware", $"the Pod is being updated to firmware {image.Version}");
        return Done(_firmware.Start(pod, image));
    }

    private ValueTask<CommandResult?> SetupPod(CommandContext ctx)
    {
        FirmwareImage image;
        try
        {
            image = FirmwareImage.Load(ctx.Command.Require("path"), ctx.Command.Require("version"));
        }
        catch (FirmwareImageException ex)
        {
            return Done(CommandResult.Error(CommandStatus.InvalidArguments, ex.Message));
        }

        return Done(_podSetup.Setup(ctx.Caller.Id, ctx.Command.Require("serial"), image));
    }

#if AURIS_DEV_TOOLS
    private ValueTask<CommandResult?> EnterLoader(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        return Done(pod.Link.TrySendEnterLoader()
            ? CommandResult.Ok(message: $"Asked Pod {pod.Serial} to enter its loader.")
            : CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} has no session that has handshaken."));
    }

    /// <summary>Opens the Pod's loader, reads its boot info and the slot an update would write, and lets it go.</summary>
    private async ValueTask<CommandResult?> InspectLoaderAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        // IsRunning, not pod.UpdatePhase: the phase is set only when the run's first report crosses the mailbox, so a run
        // just accepted would still look idle here and both would open the loader.
        if (_firmware.IsRunning(pod.Serial) || _firmware.LoaderPathOf(pod.Serial) is not { } path)
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} is not in its loader, or an update is using it.");
        }

        try
        {
            await using var loader = await _loaderOpener.OpenAsync(path, ctx.CancellationToken);
            var bootInfo = await loader.GetBootInfoAsync(ctx.CancellationToken);
            string plan;
            try
            {
                var decided = await new SlotWriter(loader, PodPartitionTable.Bytes).PlanAsync(ctx.CancellationToken);
                plan = $"slot {PodFlashLayout.SlotName(decided.Slot)}{(decided.WritePartitionTable ? " + partition table" : "")}: {decided.Reason}";
            }
            catch (FirmwareImageException ex)
            {
                plan = $"refused: {ex.Message}";
            }

            return CommandResult.Ok(
                new { LastBootedPartition = bootInfo.LastBootedPartition, Plan = plan },
                $"Loader of Pod {pod.Serial}: last booted partition {bootInfo.LastBootedPartition}; an update would write {plan}.");
        }
        catch (IOException ex)
        {
            return CommandResult.Error(CommandStatus.Conflict, $"The loader could not be read: {ex.Message}");
        }
    }
#endif

    private ValueTask<CommandResult?> CancelFirmwareUpdate(CommandContext ctx) =>
        Done(TryGetPod(ctx, out var pod, out var error) ? _firmware.Cancel(pod.Serial) : error);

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

#if AURIS_DEV_TOOLS
    // ------------------------------------------------- developer surface (docs/service/18-release-variants.md §18.1, docs/service/19-per-pod-overrides.md §19)

    private ValueTask<CommandResult?> ForceResync(CommandContext ctx) =>
        ForwardToPair(ctx, new PairCommand(PairCommandKind.ForceResync));

    /// <summary>
    /// docs/service/16-pod-protocol.md §16.1: injection, not state. The frame tells the Pod to behave as though the user had just done this on its
    /// display, so it goes straight to the PodLink rather than through the pair — the Pod's own replayed bracket comes
    /// back up the normal input path and is what actuates anything. Deliberately usable on an unpaired Pod, where the
    /// firmware's own handling of input it has nowhere to send is exactly what one would want to exercise.
    /// </summary>
    private ValueTask<CommandResult?> InjectVolume(CommandContext ctx)
    {
        var level = double.Parse(ctx.Command.Require("level"), NumberStyles.Float, CultureInfo.InvariantCulture);
        return Done(Inject(ctx, "inject-volume", new SetVolume { Volume = VolumeScale.ToWire((float)(level / 100.0)) }, $"level {level}"));
    }

    private ValueTask<CommandResult?> InjectMute(CommandContext ctx)
    {
        var on = ctx.Command.Require("state").Equals("on", StringComparison.OrdinalIgnoreCase);
        return Done(Inject(ctx, "inject-mute", new SetMute { Muted = on ? (byte)1 : (byte)0 }, on ? "mute on" : "mute off"));
    }

    private CommandResult Inject<T>(CommandContext ctx, string verb, in T message, string what)
        where T : unmanaged, IControlMessage
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error!;
        }

        // Injection is a developer tool on the Pod too: Release firmware drops it, so it is refused here rather than sent
        // to vanish (docs/root/05-interoperability.md §5.7). A live Pod's build type always comes from this session's Handshake.
        if (pod.IsLive && !(pod.BuildType ?? PodBuildType.Release).HasDevTools())
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} runs Release firmware, which does not take injection.");
        }

        if (!pod.Link.TrySend(in message))
        {
            return CommandResult.Error(CommandStatus.Conflict, $"Pod {pod.Serial} has no live session to inject into.");
        }

        // docs/service/20-trace-stream.md §20.1: the bracket the Pod replays is indistinguishable from a real finger, so the trace says what caused it.
        // Queued only once the frame was accepted, so a refused injection leaves no note. The Pod's answer has to make a
        // full round trip (at least one 1 ms interrupt interval each way on real USB) before it reaches the same mailbox,
        // so in practice the note comes first; TraceTests checks the order rather than assuming it.
        _pairing.NoteCommand(pod.Serial, verb, what);

        _logger.LogInformation("Injected {What} into Pod {Serial}", what, pod.Serial);
        return CommandResult.Ok(_registry.ToInfo(pod), $"Injected {what}; the Pod answers on its own input path.");
    }

    private ValueTask<CommandResult?> GetPodTunable(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        var key = ctx.Command.Get("key");
        if (key is null)
        {
            return Done(CommandResult.Ok(TunableCatalog.All.Select(d => ToInfo(pod, d)).ToArray()));
        }

        return Done(PodTunableNames.TryGet(key, out var definition)
            ? CommandResult.Ok(ToInfo(pod, definition))
            : CommandResult.Error(CommandStatus.NotFound, $"Unknown Pod tunable '{key}'."));
    }

    private async ValueTask<CommandResult?> SetPodTunableAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        var key = ctx.Command.Require("key");
        if (!PodTunableNames.TryGet(key, out var definition))
        {
            return CommandResult.Error(CommandStatus.NotFound, $"Unknown Pod tunable '{key}'.");
        }

        // Rejected rather than clamped: Nexus clamps what the user types to the same range, so a value out of it here
        // is a client's mistake to report, not one to correct quietly. The Pod clamps again and its echo is shown.
        if (!long.TryParse(ctx.Command.Require("value"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            || value < definition.Min || value > definition.Max)
        {
            return CommandResult.Error(CommandStatus.InvalidArguments,
                $"'{key}' must be a whole number between {definition.Min} and {definition.Max}.");
        }

        pod.Tunables = (pod.Tunables ?? PodTunables.None).With(definition.Key, value);
        return await SaveTunablesAsync(ctx, pod, () => ToInfo(pod, definition), $"Saved {key} = {value} for Pod {pod.Serial}.");
    }

    private async ValueTask<CommandResult?> ResetPodTunableAsync(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return error;
        }

        var key = ctx.Command.Get("key");
        if (key is null)
        {
            // No key: drop the whole override set, which is what returning a Pod to its firmware defaults means (docs/service/18-release-variants.md §18.2).
            pod.Tunables = null;
            return await SaveTunablesAsync(ctx, pod, () => TunableCatalog.All.Select(d => ToInfo(pod, d)).ToArray(),
                $"Cleared every saved tunable for Pod {pod.Serial}; it runs on its own defaults.");
        }

        if (!PodTunableNames.TryGet(key, out var definition))
        {
            return CommandResult.Error(CommandStatus.NotFound, $"Unknown Pod tunable '{key}'.");
        }

        var remaining = (pod.Tunables ?? PodTunables.None).With(definition.Key, null);
        pod.Tunables = remaining.IsEmpty ? null : remaining;
        return await SaveTunablesAsync(ctx, pod, () => ToInfo(pod, definition),
            $"Cleared {key} for Pod {pod.Serial}; it runs on the Pod's own default of {definition.Default}.");
    }

    /// <summary>
    /// Persists, then sends the whole set to the Pod at once when it is connected (docs/root/05-interoperability.md §5.3): every save is a full
    /// transfer, its absent tunables back to their defaults. The reply says it was sent; whether the Pod took it arrives
    /// with its echo, as a <c>pod-changed</c>, and shows in <c>get-pod-tunable</c>.
    /// </summary>
    private async Task<CommandResult> SaveTunablesAsync(CommandContext ctx, PodEntry pod, Func<object> data, string message)
    {
        _registry.IsDirty = true;
        pod.TunablesDelivered = false;
        pod.Link.SetTunables((pod.Tunables ?? PodTunables.None).ToSetPayload());
        var sent = pod.Link.TransferTunables();

        await _publisher.FlushAsync(ctx.CancellationToken);
        if (pod.IsPresent)
        {
            _publisher.PodChanged(pod);
        }

        _publisher.PruneAndAnnounce();
        return CommandResult.Ok(data(), sent
            ? $"{message} Sent to the Pod."
            : $"{message} The Pod receives it when it next connects.");
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: the detach a departure would have caused. Handed to the Orchestrator with the reply slot rather than done
    /// here, because tearing a session down is its job (docs/service/03-macro-architecture.md §3.1) — the same hand-off <see cref="ForwardToPair"/> uses.
    /// </summary>
    private ValueTask<CommandResult?> DropPod(CommandContext ctx)
    {
        if (!TryGetPod(ctx, out var pod, out var error))
        {
            return Done(error);
        }

        if (!_inbox.Post(new PodDropRequested(pod.Serial, ctx.Reply)))
        {
            return Done(CommandResult.Error(CommandStatus.ShuttingDown, "Auris Service is shutting down."));
        }

        return Done(null);
    }

    /// <summary>
    /// docs/service/21-pipe-surface-audit.md §21: forces a write even when nothing is dirty, so the persistence round-trip can be exercised on demand rather
    /// than only as a side effect of a mutating command.
    /// </summary>
    private async ValueTask<CommandResult?> SaveNowAsync(CommandContext ctx)
    {
        _registry.IsDirty = true;
        await _publisher.FlushAsync(ctx.CancellationToken);
        return CommandResult.Ok(message: $"Wrote {_paths.StateFile}.");
    }

    private ValueTask<CommandResult?> ReloadState(CommandContext ctx)
    {
        if (!_inbox.Post(new StateReloadRequested(ctx.Reply)))
        {
            return Done(CommandResult.Error(CommandStatus.ShuttingDown, "Auris Service is shutting down."));
        }

        return Done(null);
    }

    /// <summary>
    /// docs/service/20-trace-stream.md §20.4. Scoped to the connection it arrives on, so two sessions may watch the same pair at different levels
    /// without either being handed what the other asked for. A serial that is not paired yet is accepted rather than
    /// refused: arming the trace before pairing is the only way to watch a re-pair from its first frame (docs/service/03-macro-architecture.md §3.15).
    /// </summary>
    private ValueTask<CommandResult?> Trace(CommandContext ctx)
    {
        var all = ctx.Command.Has("all");
        var serial = ctx.Command.Get("serial");
        if (all == (serial is not null))
        {
            return Done(CommandResult.Error(CommandStatus.InvalidArguments,
                "trace needs exactly one target: --serial <serial> for one pair, or --all for every pair including future ones."));
        }

        // No --level means "start watching": the useful default is the semantic view, not silence.
        var level = ctx.Command.Get("level")?.ToLowerInvariant() switch
        {
            "off" => TraceLevel.Off,
            "frames" => TraceLevel.Frames,
            _ => TraceLevel.Semantic,
        };

        var target = all ? TraceSubscriptions.AllPairs : serial!;
        _traceSubscriptions.Set(ctx.Caller.Id, target, level);

        // Applied here, not left to the TraceLevelsChanged message Set just queued: that one is handled after this reply,
        // so "OK: tracing" would otherwise reach the client before any pair knew it — and whatever happened in between
        // would be missing from a trace the client was told was running. This handler already runs on the Orchestrator's
        // loop, so reaching the pairs directly is allowed; the level lands in each pair's mailbox ahead of anything the
        // client does next. The queued message stays, for the subscription changes that do not come through here (docs/service/20-trace-stream.md §20.4).
        _pairing.RefreshTraceLevels();

        var info = new TraceSubscriptionInfo(target, level, _traceSubscriptions.TracedPairs(ctx.Caller.Id));
        var message = level == TraceLevel.Off
            ? $"Stopped tracing {target}."
            : $"Tracing {target} at {level.ToString().ToLowerInvariant()}. Events reach this connection only, and only in JSON mode.";
        return Done(CommandResult.Ok(info, message));
    }

    private static PodTunableInfo ToInfo(PodEntry pod, TunableDefinition definition) =>
        new(
            pod.Serial,
            definition.Name,
            pod.Tunables?.Get(definition.Key)?.ToString(CultureInfo.InvariantCulture),
            definition.Default.ToString(CultureInfo.InvariantCulture),
            definition.Description,
            definition.Min,
            definition.Max,
            pod.TunablesDelivered,
            pod.AdoptedTunables is { } adopted && adopted.TryGetValue(definition.Key, out var value) ? value.ToString(CultureInfo.InvariantCulture) : null,
            definition.Group.ToString().ToLowerInvariant(),
            pod.TunablesDetail);
#endif

    private ValueTask<CommandResult?> GetSetting(CommandContext ctx) =>
        Forward(ctx, async () => CommandResult.Ok(await _settings.GetAsync(ctx.Command.Get("key"), ctx.CancellationToken)));

    private ValueTask<CommandResult?> SetSetting(CommandContext ctx)
    {
        var key = ctx.Command.Require("key");
        var value = ctx.Command.Require("value");

        if (!_settings.TryGetDefinition(key, out _))
        {
            return Done(CommandResult.Error(CommandStatus.NotFound, $"Unknown setting '{key}'."));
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

        if (!_settings.TryGetDefinition(key, out _))
        {
            return Done(CommandResult.Error(CommandStatus.NotFound, $"Unknown setting '{key}'."));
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
        bool AvailableWhileInitializing = false,
        IReadOnlyList<CommandOptionDefinition>? Options = null)
    {
        public IReadOnlyList<CommandOptionDefinition> Options { get; } = Options ?? [];
    }
}
