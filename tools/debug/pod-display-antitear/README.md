# pod-display-antitear (planned, not yet implemented)

Nothing has been built here yet. This folder exists as a placeholder so the
next session has a home for the code — the actual plan lives in
`docs/clipboard/pod-antitear-test-plan.md`. Read that file before writing
any code here.

## One-line summary

Third Pod firmware brick. Unlike P0 (`pod-display-bringup`) and
`pod-display-lvgl`, which both ported existing vendor demos near-verbatim,
this brick has to contain original Auris-authored firmware logic: a custom
on-screen test scene that deterministically reproduces the tearing already
confirmed on real hardware (see `pod-display-lvgl/README.md`, "Result:
tearing confirmed on real hardware"), a probe of whether GPIO 18 is the
CO5300's unread TE line, and either a real TE-gated anti-tearing mechanism
or a fallback interim mitigation, depending on what that probe finds.

## Before writing code

Read, in order:

1. `docs/clipboard/pod-antitear-test-plan.md` — the full plan: milestones,
   the no-SWD/no-scope debugging constraint, the decision gate after the
   GPIO 18 probe, and open questions flagged rather than pre-decided.
2. `tools/debug/pod-display-lvgl/README.md` — the vendored-infrastructure
   recipe (`bsp/`, trimmed `lvgl/`, `lv_port/`) this brick reuses as-is, and
   the confirmed tearing result this brick exists to investigate.
3. `docs/clipboard/pod-display-rendering.md` ("Frame cadence") — the
   source-level diagnosis of the TE gap this brick tests against.

Build and check in with the user after each milestone in the plan doc —
this brick's whole debugging method is the user watching the physical panel
and reporting back, so flashing once at the end and hoping it's all correct
isn't going to work here.
