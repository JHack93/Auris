# Auris Nexus

Companion app — configuration/monitoring GUI for the Auris ecosystem (root `CLAUDE.md` §3).

Full architecture, screens, visual language, and open items: **[`CLAUDE.md`](CLAUDE.md)** — this file is
intentionally just a pointer, not a second source of truth.

## Status

**First draft: back end only.** The pipe client, state mirror, startup sequence and local settings are built and
tested; the UI is a placeholder page, deliberately, until the back end is signed off. `CLAUDE.md` §5's screens and
§8's visual language are untouched by this draft.

What exists:

| Area | Type | Doc |
|---|---|---|
| Pipe client: typed commands, typed events, reconnect + rehydrate | `Client/NexusClient.cs` | §4 |
| Dev-Release surface: injection, pod tunables, trace subscription | `Client/NexusClient.cs` (`#if AURIS_DEV_TOOLS`) | §7.2, §7.3 |
| Command-string builder/escaper matching Service's tokenizer | `Client/CommandLine.cs` | §4 |
| In-memory mirror, push-updated only | `State/NexusState.cs` | §4.1, §4.2 |
| Startup sequence (settings → service → connect → hydrate) | `Startup/StartupSequence.cs` | §3.3 |
| Session-scoped single-instance guard + activation signal | `Startup/SingleInstanceGuard.cs` | §3.2 |
| Local settings in Service's own `SettingInfo` shape, merged view | `Settings/` | §5.4, §10 |
| Release variants (`AURIS_DEV_TOOLS`, absent not refused) | `Directory.Build.targets` | §7.1 |

## Running the back end without a UI

```
dotnet run --project src/Auris.Nexus -- --headless
```

Runs the real startup sequence against a real Auris Service, prints the hydrated state, then streams pushed events
until Ctrl+C. Pair it with `tools/debug/Auris.VirtualPod` to exercise Pod-driven changes with no hardware attached.

Without the switch the app opens its Photino window on a placeholder status page — enough to prove the back end
hosts and hydrates inside its real host, nothing more.
