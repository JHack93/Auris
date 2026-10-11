# 11. Test Tools

The rules every developer tool that drives an Auris component follows. Two tools follow them today: Virtual Pod, which emulates a Pod for Service ([service §9](../service/09-debug-bridge.md)), and the Pod test bench, which drives a real Pod without Service ([pod §11](../pod/11-test-bench.md)). Both were built to them in October 2026, after the duplex campaign's console bench ([pod §2.9](../pod/02-usb-transport.md)) produced traces that looked like a silent Pod when it was not. A new tool follows them too, or says which one it breaks and why.

## 11.1 Principles

1. **Layered.** A transport seam at the bottom, threadless logic above it, front ends on top. The logic is tested without hardware, and the same logic drives a real device and an emulated one.
2. **Deterministic where possible.** The clock and the transport are injected, so a test controls time and the wire.
3. **An agent-first control surface.** A control pipe, current user only, takes one command line and answers with one JSON line (`{"ok":true,"result":…}` or `{"ok":false,"error":"…"}`). `ctl` sends one command and exits non-zero on failure, `watch` streams the trace, and `shutdown` stops the tool gracefully.
4. **Diagnosable.**
   - All the tool knows is one `state` document.
   - Waits are triggered by events, never by polling ([§4.1](../../CLAUDE.md)), and a timeout says what was there instead.
   - Every layer writes to one trace, stamped when the entry is written, kept in memory and in a JSONL file flushed per line.
5. **An action returns when it is done**: a send once the transfer completed, a stop once the pending read was cancelled. The caller never sleeps to let it finish.
6. **A GUI is only a client** of the control pipe, with no logic of its own.
7. **Generators and checkers are opt-in modules**, off unless asked for, so a quiet run means only what was asked happened.
8. **Say what the tool does not cover**, in its chapter and its README.
9. **Verification** takes four things:
   - unit tests;
   - a run on real hardware;
   - a build in all three configurations;
   - a live session driven only through the control surface.
