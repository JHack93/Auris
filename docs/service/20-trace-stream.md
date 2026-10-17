# 20. AurisPair Trace Stream

Designed, built and tested 2026-09-21. A read-only live view of what an AurisPair is doing, pushed over the ordinary pipe as events, for a dev-tools terminal in Auris Nexus. Everything here is `#if AURIS_DEV_TOOLS` ([§18.3](18-release-variants.md)) — a normal release does not carry the commands, the events, or the emit sites.

## 20.1 What Is Traced, and Why AurisPair

The subject is **AurisPair** ([§3.6](03-macro-architecture.md)), not the two links it owns. PodLink and AudioLink move bytes; AurisPair is where the decisions live — whether a Pod event is forwarded to the endpoint, whether an audio change is echoed back as a `StateSync` or swallowed as our own, whether a change bracket is suppressing, whether input is being discarded as residue from a previous pairing ([§3.15](03-macro-architecture.md)). Those decisions are exactly what is invisible today: a suppressed event and an event that never happened look identical from outside the process.

Firmware-internal counters are explicitly **not** in scope. They belong to the Pod, and Service does not know them.

**Pipe commands are traced as causes, from every session, without naming the session** (decided 2026-09-21; events themselves carry no originator, [§5](05-command-surface.md)). Otherwise a terminal watching a pair while a second client acts sees an effect with no visible cause. Each is an atomic occurrence with origin `command`:

- **Addressed to the pair**: `set-volume`, `set-mute`, `toggle-mute`, `force-resync` — including one **refused** because the pair was not operational, which level 1 must not swallow (§20.2).
- **Reaching the pair indirectly**, noted just ahead of the effect they cause: `set-name` on the paired endpoint (a new `AudioName` follows), `unpair` and `forget` (the pair's last event), `pair` (on the pair being replaced, then on the new one), `drop-pod` (the suspension that follows), `reload-state` (on every pair before it is destroyed, and again on every rebuilt one), and `inject-volume` / `inject-mute` (since 2026-09-30, [§22.2](22-first-real-pod-run.md): the bracket the Pod replays has origin `pod` like a real finger, so the note ahead of it is the only thing that tells it apart; posted once the frame is accepted, so a refused injection leaves none).

The note is posted into the pair's own mailbox, so it is ordered with everything else the pair does, and a pair being torn down drains it before it goes. `AurisPair.NoteCommand` and its `PairingManager` wrappers are `[Conditional("AURIS_DEV_TOOLS")]`, so a normal release does not even post the message.

## 20.2 Two Verbosity Levels: an Abstraction Axis, Not an Interestingness One

The level chooses **granularity**, not which occurrences matter:

| Level | What it emits |
|---|---|
| 0 | Nothing. Default. |
| 1 | One event per **semantic occurrence**. A whole change bracket (`ChangeStart` → n × `VolumeChanged` → `ChangeEnd`, [§16.3](16-pod-protocol.md)) collapses into a single "volume changed 40 → 55" event. |
| 2 | Every frame as it is handled, **plus** the level-1 summary emitted on bracket close. |

Coalescing costs almost nothing to build because AurisPair already tracks the bracket for functional reasons (`_suppressing`, `_lastChangePacket`, the `ChangeStart`/`ChangeEnd` handling). Level 2 taps each frame; level 1 taps the same state machine on close. One source, two taps, level 1 being level 2 with the frames suppressed.

Three consequences that are part of the design, not accidents of it:

- **Level 1 is retrospective.** A summary can only be emitted once the bracket closes, so a drag in progress shows nothing until the user lets go. Level 2 is live. That is the real trade between them, and it is worth a word in the viewer's UI, because otherwise a slow gesture looks like a wedged service.
- **A bracket closes two different ways**, and the summary must say which: a real `ChangeEnd`, or the sliding `change-timeout-ms` expiring without one ([§3.6](03-macro-architecture.md)). The second means a Pod that stopped talking mid-gesture, which is the more interesting case, and collapsing both into "volume changed" would hide it.
- **Level 1 must never be silent when something happened.** A bracket discarded entirely — swallowed as stale residue ([§3.15](03-macro-architecture.md)), or dropped because the pair was not operational — still emits one event saying it was discarded and why. An abstraction that lies by omission is untrustworthy exactly when it is needed.

Occurrences that are already atomic — handshake outcome, a forced resync (and **which** of its call sites fired, which nothing records today), operational ↔ suspended transitions, endpoint faults — have nothing to bundle. They appear identically at both levels. The rule is therefore "one event per semantic occurrence", which means coalescing for brackets and identity for everything else.

## 20.3 Event Shape

Two distinct event names rather than one event with a flag, so a client cannot confuse them by accident and a viewer can style them without parsing anything:

- **`trace-frame`** — one handled frame or decision. Fields: `serial`, `bracket` (nullable), `seq`, `ts`, and the decoded payload.
- **`trace-summary`** — one semantic occurrence. Fields: `serial`, the same `bracket`, `seq`, `ts`, plus the span it covers (`first-ts`, `last-ts`, `frame-count`), how it terminated, start and end value, direction of origin (Pod touch vs. external mixer change), and duration.

The fields that carry the grouping:

- **`serial`** — which pair the event came from. Required for `--all`, where several pairs interleave.
- **`bracket`** — an id issued when a bracket opens, stamped on every frame in it, repeated on its summary. This is the join key, and it exists **before** the summary does, which is what makes live grouping possible: a viewer seeing an unknown `bracket` opens a provisional group and indents subsequent frames under it, then fills the header in when the summary lands. Scoped **per pair**, so the viewer's key is `(serial, bracket)` and each AurisPair owns its own counter as a field on its own loop — no shared counter, no cross-pair contention on a hot path.
- **No bracket** for the atomic occurrences above. They render flat and never get a header, which a viewer must be able to tell or it waits forever for a summary that is not coming. **On the wire this is an absent `bracket` key, not an explicit `null`**: the pipe omits every null field (`PipeProtocol.JsonOptions`, `WhenWritingNull`), as it does for every other nullable field on every DTO. A viewer must treat a missing `bracket` as atomic — test for absence or null together (`data.bracket == null` in JavaScript, a nullable property after deserializing in C#), never `=== null` or a raw `GetProperty("bracket")`, which throws. Decided 2026-09-21 over always writing the key or adding an explicit `atomic` marker: one rule for the whole pipe beats one exception for one field.
- **`seq`** — per-pair monotonic, for stable ordering and gap detection.
- **`ts`** — Service-side, sub-millisecond. Pipe delivery order under load is not occurrence order.

The rendering — summary pushed above its frames, indented, coloured — is Nexus's problem. What this section fixes is that the data makes it *possible* without inferring anything from arrival order or timing, which both `--all` interleaving and timeout-closed brackets would break.

**Emitting the summary at level 2 as well** was considered for confusion risk and kept: the distinct event name and the explicit covered span make it unmistakably retrospective, and a reader can verify a group at a glance by checking the frame count against what was printed. It also means a raw trace is readable without a second terminal running alongside it. The covered span earns its place twice over — for a timeout-closed bracket, the gap between `last-ts` and `ts` is visible, and that dead time is itself the reason the bracket closed.

## 20.4 Subscription and Addressing

`trace --serial <S> --level <off|semantic|frames>` (levels 0, 1 and 2 above), and `--all` meaning every pair **including ones created later** — otherwise multi-Pod testing means re-subscribing by hand after every pairing.

- **Subscriptions live on the UI Pipe Session, keyed by serial — not on the AurisPair instance.** Pairs are constructed and destroyed by `pair`/`unpair`/`forget`, so an instance-held subscription would go dark across a re-pair, which is precisely the moment [§3.15](03-macro-architecture.md)'s residue swallowing is worth watching. For the same reason `trace --serial` on a Pod with no pairing is **accepted**, not refused: it arms the trace and starts emitting once the pair exists.
- **Effective level per pair = the maximum any subscribed session asks for**, and **delivery is filtered per session** against that session's own subscription. This pairing is the whole answer to "can two sessions trace at once": they can, because each session has its own outbound channel so nothing interleaves between them, and because a session watching at `semantic` is never handed raw frames merely because another session asked for them. Exclusive ownership was considered and rejected — it would still need the same disconnect-release plumbing, plus a `conflict` at the moment someone most wants to look at something. Production stops entirely when the last subscriber drops. An explicit `--serial` wins over `--all`, so one pair can be watched in detail while the rest stay at summary level.
- **The subscribing session is identified by `ICommandCaller.Id`**, which is now the UI Pipe Session's own id. It had been a freshly generated Guid unrelated to any session, used only as a log description; that was a wrong lead in the logs as well as unusable here. It is not an authorization token — nothing is decided from it ([§10.2](10-security.md)).
- **Only a JSON-mode connection can subscribe** (2026-10-14). Events reach only a session switched with `mode --output json`; a text-mode session's `trace` is refused with `invalid-arguments` naming that command, rather than accepted for a subscription that could never deliver. `--output json` on the `trace` line itself does not count, since it formats only that reply ([§5](05-command-surface.md)): the case that cost a hardware test, which subscribed that way and waited in silence. `--level off` is always accepted.
- **Recomputation must also fire on disconnect, including an abrupt one.** A dev terminal that is killed rather than closed would otherwise leave its pair tracing forever with nobody listening. `UI Pipe Registry` already unregisters on disconnect; this hooks the same place.

## 20.5 Zero Cost When Off

Two layers, because "off" means two different things.

**In `Release`, the code is not there.** `[Conditional("AURIS_DEV_TOOLS")]` on the tracer methods: the compiler removes the call sites *and* their argument expressions, so nothing survives into the binary. This is the sanctioned pattern for gating **outside** the command layer — [§18.3](18-release-variants.md)'s "declares itself Dev-only by not being declared" works for a catalog entry, but trace emit sites sit inside AurisPair's hot path, and scattering `#if` through a state machine invites a gated block drifting out of step with the code around it.

**In `Dev-Release` with tracing off, the pair builds nothing.** The decision is local and happens *before* construction — no trace object allocated, no bracket id issued, no timestamp taken, nothing handed to the Orchestrator for a downstream filter to discard. Filtering at the registry would still pay an allocation and a mailbox hop per frame, which is the cost this design exists to refuse.

What makes that structurally true rather than merely intended: the effective level is **pushed to each pair** when subscriptions change, as a message through that pair's existing mailbox, and held as a plain field on its loop. The pair never asks anyone at emit time — no registry lookup, no subscriber count, no shared state read, and therefore no `volatile`, no `Interlocked` and no lock, since only the loop ever touches it ([§4](04-concurrency.md)). The guard is a field compare, and failing it means control never enters the block that would build anything.

Two traps that would quietly undo this:

- **Argument evaluation must sit behind the guard.** `Trace(2, new FrameTraced(...))` allocates the record before the call decides to discard it. The check comes first; the payload is constructed inside it.
- **Trace-only bookkeeping must not be maintained when off.** The bracket state that already exists for functional reasons costs nothing extra, but the bracket id counter, the first/last timestamps and the frame count are the tracer's own, and incrementing them for nobody is exactly the creeping overhead being guarded against. The consequence is that arming a trace **mid-bracket** yields a summary whose counters missed the frames already gone by; per §20.2's never-silent rule it is emitted flagged `partial`, rather than suppressed.

## 20.6 Backpressure

A trace flood can only hurt the session doing the tracing, since outbound queues are per-session ([§3.10](03-macro-architecture.md)) — a normal client is unaffected, which falls out of the existing design for free.

For trace events specifically the policy is **drop plus a dropped-count marker** (`trace-dropped`, carrying the count), not the hard disconnect that a full queue triggers for state events. Dropping the terminal during the exact burst being observed is the worst available outcome; the hard disconnect stays where a gap really does mean divergence. `trace-summary`'s `frame-count` then closes the loop: a viewer that received fewer frames than the summary claims knows some were eaten and can render "12 of 15 shown" rather than presenting a partial bracket as a complete one.

**It is the newest trace line that is dropped, not the oldest** — this section said drop-oldest until the implementation found the reason it cannot be. A session has **one ordered outbound channel** shared by responses, state events and trace lines ([§3.10](03-macro-architecture.md)), so "drop the oldest" would mean discarding whatever sits at its head, which may be a command's response or a state event. That is precisely the divergence the hard disconnect exists to prevent, reintroduced through the back door. Dropping the newest trace line is the only variant that leaves both untouched, and the marker makes the gap visible either way.

## 20.7 Not Log Access

This does not contradict [§11](11-logging.md)'s "no log-query command in the command surface". A trace event is structured state about one pair's decisions, produced on demand and never written to disk; the file and Event Log channels are untouched, and nothing here reads, queries, filters or paginates them. Mirroring Serilog into the pipe was considered for this purpose and rejected: it would have needed the sink to suppress its own subsystem to avoid a feedback loop (a log line about a pipe write causing a pipe write), would truncate against `MaxLineBytes`, and would hand a client formatted text to re-parse instead of a typed event.

## 20.8 What the Tests Found (2026-09-21)

Three defects, each a place where the implementation contradicted a rule already written above:

- **Summaries were delivered at the production level, not at `semantic`.** `PairTracer` tagged summaries and atomic events with the pair's effective level, so while any session traced at `frames` they were tagged `frames` and a `semantic` session's delivery filter rejected them — it received nothing at all, which §20.4's "two terminals at different levels do not fight" rules out. Frames are tagged `frames`, and everything else `semantic`, whatever is being produced.
- **A bracket cut short by a suspension disappeared.** Losing either side mid-gesture cancelled suppression without telling the tracer, so level 1 went silent — against §20.2's third consequence — and the dead bracket's id was stamped on the frames that followed, filing them under a gesture that no longer existed. Such a bracket now closes as `discarded` with the reason (the Pod or the endpoint went away, the endpoint changed, the endpoint faulted), and its id is released. The endpoint-fault path had deliberately emitted nothing ("its summary would be fiction"); a `discarded` summary is not fiction, and silence was the thing §20.2 forbids. `PairTracer` also now releases a bracket's id when tracing is off, so one opened before the level dropped cannot resurface later.
- **`trace` replied before any pair knew.** The subscription change reached the pairs through a queued Orchestrator message handled *after* the reply, so "OK: tracing" could reach the client ahead of the level, and what happened in between was missing from a trace the client had been told was running. The router, already on the Orchestrator's loop, now pushes levels to the pairs before replying.

**One race is inherent and both outcomes are right.** Removing a paired endpoint suspends the pair either through discovery (`suspended`) or through a Core Audio echo still in flight reaching the dead endpoint first (`endpoint-fault`, then the `discarded` bracket). A viewer must treat either as the suspension. The tests accept both rather than pinning one.
