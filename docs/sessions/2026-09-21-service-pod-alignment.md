# 2026-09-21 — Aligning Auris Service with the firmware, and two decisions

Session note, written so the work can be picked up on another machine. It is a **record, not a
source of truth**: every decision below was written into the component documents in the same change
that made it, and those are what to read and cite — `src/Auris.Service/CLAUDE.md` §3.15, §16.2,
§16.6, §18, §14, the root `CLAUDE.md` §4.3/§5.2, and `src/Auris.Pod/CLAUDE.md` §2.7/§9. Where this
note and a `CLAUDE.md` disagree, the `CLAUDE.md` is right.

Four commits, `ff98f07..08cf958`, pushed to `origin/main`. Build at 0 warnings, 260 tests green
(228 Service + 32 Virtual Pod), verified on Windows.

## What the session started as

An audit: what does Auris Service need, given ~30 commits of firmware progress. The answer was one
live break, one half-done rule, and no wire-level mismatches.

## What was done

**`bfe6e6f` — `ResyncRequest` (0x86) is answered.** The firmware had been sending it since
2026-09-19 and `PodLink`'s dispatcher had no case for it, so it fell to "unexpected message from
Pod". That cost two things: the Pod's only recovery from a lost post-`ChangeEnd` `StateSync` was a
dead end, leaving it in `UNANSWERED` with every gesture silently reverted; and a legal frame pushed
the session into `Warning` for the rest of its life. Now answered with a forced `StateSync`, ahead
of the operational gate and outside suppression — the three branches "unconditionally" (§16.6)
actually turns on. Same commit implements §16.2's pre-handshake inbound drop, which had been
carried as open: `Forward` already refused to dispatch an orphan frame into a pair, so the
corruption that rule was written for could not happen, but a dropped frame still *reported*, and a
dead session's leftovers were making a fresh session look faulty. Also fixed
`ControlFrameTests.MessageIds_AreSplitByDirection`, which was already red on `main` — it had never
been told about `0x86`.

**`de74a3d` — elevation is no longer the gate for dangerous commands.** Two release variants of each
PC-side component (normal and **Dev-Release**) installed by a **Dev Installer**; injection and other
dangerous commands exist only in the Dev build. Written once in the new Service §18, with the root's
cross-cutting half in §4.3/§5.2; the eight places that described elevation as the gate now point
there rather than being independently rewritten. §10.2 still documents the impersonation check
because the code still performs it — what replaces it depends on §18.3.

**`3ff94eb` + `08cf958` (docs half) — the Pod's defaults are its configuration.** The documents had
said "Service-owned calibrations are re-sent each session", which read literally describes a Pod
with no working configuration until the PC speaks. Corrected: the Pod owns its timing defaults and
**normally runs on them with nothing sent to it**; the PC holds an optional **per-Pod override**,
keyed by serial, editable only in a Dev-Release, transmitted only where one was deliberately saved.
And **Service never correlates its own values with a Pod's by any means** — an override is an
arbitrary figure the developer picks for one unit, sent regardless of what Service runs. Finding a
working combination is manual calibration and the developer's responsibility. An earlier pass in
this session invented a "drift detection" obligation for Service out of that stale sentence; it was
rejected and is retired. The physics survives as a guideline only, never as something code computes
or enforces.

**`08cf958` — re-pair residue (new §3.15).** Reproduced as a failing test first: a drag aimed at the
microphone continued onto the speakers, setting it to the value the user had been choosing for
something else. Two halves, each covering what the other cannot. Service pushes
`StateSync{Flags: None}` after the old pair is disposed and before the new one exists, where nothing
can race it — the Pod drops its controls, force-closes any open bracket, and *therefore* adopts the
new endpoint's values on arrival instead of filtering them out as a mid-gesture echo. And a pair
replacing a previous association swallows input until the Pod shows a bracket boundary
(`ChangeStart` honoured, `ChangeEnd` dropped), keyed on that boundary rather than a timer because it
mirrors what the firmware does with its own residue and cannot mis-fire on a slow gesture. Only
replacements swallow, so Virtual Pod's deliberately unbracketed REPL input still works.

## Pod/Service consistency audit — no mismatches

Checked and matching: VID/PID (`0x1209`/`0x4155`), device interface GUID, endpoint selection
(firmware declares Interrupt then Bulk; Service filters on transfer type), packet size (64 both
sides, short packets and ZLPs handled), protocol constants (same schema generates both), message
coverage (firmware handles all seven S→P, Service now all six P→S), the serial descriptor, and the
timing defaults. Nothing here would break a joint run.

## Open, in priority order

1. **Answer needed before any Dev-Release work: should the debug bridge / Virtual Pod be in a
   Dev-Release?** `AURIS_DEBUG_BRIDGE` is defined for every **non-`Release`** configuration today,
   so adding a Dev-Release configuration would pull it in *by accident* rather than by decision.
   Do not let that condition decide it (§18.3).
2. **Dev-Release build mechanism.** Three configurations: `Debug` keeps its own debug-only code
   (backdoors, instrumentation); `Release` and `Dev-Release` are both release versions differing in
   included code. Ruled out: deriving the Dev surface from `!= Release`. Left to choose: symbol
   names, where the condition lives, avoiding duplicated property blocks.
3. **The injection command** (`SetVolume`/`SetMute`, §16.1). Blocked on 2, not on being written —
   the firmware side is done and hardware-confirmed.
4. **Per-Pod override persistence** (likely `state.json`, so a schema bump — §3.7), the command
   shape, and Bulk-channel delivery. Not urgent.
5. **Deferred: a Pod that wrongly concludes Service is gone has no recovery path** (§14). It leaves
   `SERVICE_UNAVAILABLE` only on a fresh `HandshakeRequest` and Service sends exactly one per
   transport. No trigger was constructed. The obvious fix is not free — the Pod treats every
   `HandshakeRequest` as a session boundary that resets flags and swallows an open bracket.
6. **Untested rather than unbuilt, and the real risk to a first joint run:** Service's WinUSB
   backend has never talked to real hardware. `docs/clipboard/winusb-backend.md` has the checklist.
7. **Known flake, unexplained:** `PairingFlowTests.PodReconnect_ResumesPairWithFreshSync` failed
   once under full-suite load and passed every run since; it appears unrelated to these changes.

## Loose ends in the documents themselves

- `docs/clipboard/todo.md` predates all of the above and does not mention any of it.
- Pod §9's group label **"Service-owned"**, and `tunables.h`'s matching comment about holding "the
  SERVICE-owned half", carry the overstatement corrected in §18.2 — the accurate word is
  *overridable from the PC*. The definition is written down where they disagree; the name and the
  code comment were left unrenamed rather than churned.
