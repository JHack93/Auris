# Pod disconnect mid-operation — tests needed

Flagged by the user (2026-09-13) during the Pod management implementation
session, deliberately left untested at the time — see
src/Auris.Service/CLAUDE.md §15.6 ("Also still to do").

- [x] **Mid-handshake**, **mid-change-bracket**, **racing an in-flight send** —
      done 2026-09-21 in `tests/Auris.Service.Tests/Pods/PodDisconnectRaceTests.cs`,
      over the simulated transport (`FakeTimeProvider` makes the timer races
      deterministic). No product defect found.
- [ ] **WinUSB-specific**: an overlapped read/write completing *after*
      `CancelIoEx` during `WinUsbPodTransport.DisposeAsync` — the drain/timeout
      logic is unexercised by any test. **Plan below, approved in principle and
      not started (2026-10-01).**

**2026-09-22 — hardware run.** A cable pull in the middle of a 21-tick drag
against the real Pod (Service §22.1): the read in flight ended as "closed",
teardown neither hung nor threw, the open bracket closed as `discarded`, and
the replug resynced cleanly. That shows disposal under live traffic is sound;
it does not show that the specific ordering — a transfer completing *after*
`CancelIoEx` — occurred, and hardware cannot force it. On 2026-10-01 a real
unplug was measured to end the read as `ERROR_GEN_FAILURE` (31) (Service
§22.2 finding 4).

---

## Plan for the WinUSB item (written 2026-10-01, to be built on another PC)

Self-contained: everything needed is here or in the files it names. Per root
§10.3 this is the agreed plan; per root §10.2 the new seam (step 1) is a new
pattern inside an existing component and was flagged to the user before
writing this — **confirm with the user before building it** if anything below
has to change shape.

### The code under test

`src/Auris.Service/Discovery/Usb/WinUsbPodTransport.cs` — the only class doing
unsafe overlapped native I/O. How it works today:

- The device handle is opened overlapped and bound to the thread pool with a
  `ThreadPoolBoundHandle` (`_bound`). Each transfer is a `Transfer` object:
  pinned buffer + `NativeOverlapped*` from `_bound.AllocateNativeOverlapped`,
  completed by the static `Complete` callback, which looks the `Transfer` up
  with `ThreadPoolBoundHandle.GetNativeOverlappedState` and calls `Finish`.
- `TryStart` submits under `_submitGate`, refusing once `_closed`; `_inFlight`
  counts submitted-not-finished transfers; `OnTransferFinished` completes
  `_drained` when it reaches 0 after close.
- `DisposeAsync`: under the gate set `_disposed`/`_closed` and `CancelAll()`
  (`CancelIoEx(_file, null)`); wait for `_drained` up to `_closeDrain()`
  (default 2 s, dev setting `usb-close-drain-ms`); dispose `_usb` and `_file`
  (closing completes what the driver did not cancel); if not drained, wait once
  more; dispose the PnP `_notification`; **dispose `_bound` only if drained** —
  freeing it with a completion outstanding would crash that callback, so it is
  leaked instead.
- `CloseForQueryRemove` (PnP callback, §3.2): under the gate set `_closed`,
  `CancelAll()`, dispose `_usb`/`_file`, return without waiting.
- `Transfer.Cancel` (per-transfer, from the read/write's `CancellationToken`):
  under the transfer's gate, if submitted and not finished,
  `CancelIoEx(owner._file, Overlapped)`.

### Suspected bug (found by reading, not yet observed)

`Transfer.Cancel` calls `CancelIoEx(owner._file, …)` with no check that the
transport is closed. After `CloseForQueryRemove`, or after `DisposeAsync` has
passed `_file.Dispose()` with a transfer still pending, `_file` is a disposed
`SafeFileHandle`. CsWin32's friendly overload takes the `SafeHandle` and calls
`DangerousAddRef` on it, which **throws `ObjectDisposedException`** on a
disposed handle (expected from how the overloads are generated — confirm by
opening the generated `PInvoke.KERNEL32.dll.g.cs`, e.g. build with
`-p:EmitCompilerGeneratedFiles=true` and look under `obj/`). The throw happens
inside the token's registration callback, so it surfaces from whoever cancels
the token — `PodLink`'s session teardown.

Scenario: Device Manager "Disable" on a Pod (query-remove) while its read is
pending, then the session is cancelled. The 2026-09-22 Disable test did not
show it, which may only mean the read had already completed by then (closing
the handle completes it). Test 4 below decides it.

Likely fix if confirmed: in `Transfer.Cancel` (and defensively
`MarkSubmitted`), skip `CancelIoEx` when `owner._closed` is set — cancelling a
closed handle is pointless, since closing it already completes everything.
Read `_closed` with `Volatile.Read`, as `OnTransferFinished` does.

### Step 1 — a seam under the transport

New `internal interface IWinUsbPipes` (same file or `Discovery/Usb/`), covering
exactly the native calls the transport makes, nothing more:

- `WIN32_ERROR Submit(bool read, byte* data, uint length, NativeOverlapped* overlapped)`
  — returns `ERROR_SUCCESS`, `ERROR_IO_PENDING` or the failure, exactly what
  `TryStart` derives today from `WinUsb_ReadPipe`/`WinUsb_WritePipe` +
  `GetLastPInvokeError`, including the `DangerousAddRef`/`Release` dance on the
  WinUSB handle.
- `void CancelAll()` and `void Cancel(NativeOverlapped* overlapped)` — today's
  two `CancelIoEx` call sites.
- `void Close()` — today's `_usb.Dispose(); _file.Dispose();`, idempotent.

The real implementation (`WinUsbPipes`, wrapping `SafeFileHandle` +
`WinUsb_FreeSafeHandle` + the two `UsbPipeInfo`) is a **literal move** of the
existing calls: no change of call order, nothing moved in or out of a lock.
The transport keeps the `SafeFileHandle` only to bind `_bound`, so the
constructor becomes `(SafeFileHandle fileForBinding, IWinUsbPipes pipes, maxPacketSizeIn, …)`
or similar; `WinUsbPodDeviceOpener.cs` (line ~114) builds the real one. Keep
`ReadFrameAsync` using `_in.MaxPacketSize` — pass it in, or expose it on the seam.

Make the static completion entry reachable from tests:
`internal static unsafe void Complete(uint errorCode, uint numBytes, NativeOverlapped* overlapped)`
(already the `IOCompletionCallback` target; only its visibility changes).
`InternalsVisibleTo Auris.Service.Tests` already exists in `Auris.Service.csproj`.
`AllowUnsafeBlocks` is on in the Service project; check the test project has
it (add if the fake needs pointers).

### Step 2 — the fake, and why it gives real `NativeOverlapped`s

`AllocateNativeOverlapped` needs a real bound handle, but nothing requires the
overlapped to ever reach the kernel. So:

- Open a temp file overlapped (`File.OpenHandle(path, FileMode.Create,
  FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose)`)
  and pass it as the binding handle. The transport binds `_bound` to it as usual.
- `FakeWinUsbPipes.Submit` records the `NativeOverlapped*` (as `nint`) and
  returns `ERROR_IO_PENDING`. It never touches the file.
- The test completes a recorded transfer whenever it chooses by calling
  `WinUsbPodTransport.Complete(code, bytes, overlapped)` — the same path a real
  completion-port callback takes, so `Finish`, `FreeNativeOverlapped`,
  `_inFlight` and `_drained` are all exercised for real.
- `Cancel`/`CancelAll`/`Close` record calls. To model the suspected bug, after
  `Close()` the fake throws `ObjectDisposedException` from `Cancel`/`CancelAll`,
  as the real `SafeHandle` overload does.
- `closeDrain`: pass a short `Func<TimeSpan>` (e.g. 100 ms) so the timeout
  branches run fast; the transport uses `Task.Delay`, not a `TimeProvider`, so
  either accept real short delays or add a `TimeProvider` parameter (prefer
  short real delays — smaller change).
- A `ManualResetEvent`/`TaskCompletionSource` in the fake signalling "submitted"
  avoids sleeping while waiting for the read loop to post its transfer.

### Step 3 — tests

`tests/Auris.Service.Tests/Discovery/WinUsbTransportRaceTests.cs`:

1. **Completion after the cancel, during dispose.** Start `ReadFrameAsync`;
   wait until submitted; start `DisposeAsync`; assert `CancelAll` was called;
   complete with `ERROR_OPERATION_ABORTED` → the read returns 0 ("closed"),
   dispose completes, `_bound` was disposed (observable via a test hook, or
   assert that a later `AllocateNativeOverlapped` would throw — choose the
   least intrusive; an `internal bool BoundReleased` is acceptable).
2. **Completion after the first drain wait, before the second.** Complete only
   after `Close()` was recorded → still drained → bound released.
3. **No completion within either wait.** Dispose returns after ~2 × drain,
   bound **not** released (deliberate leak); then complete the transfer late →
   no crash, the read returns 0.
4. **Query-remove, then the reader's token is cancelled** (the suspected bug).
   Read pending with a cancellable token; `CloseForQueryRemove()`; cancel the
   token → must not throw. Expected to fail today with the fake throwing like a
   disposed `SafeHandle`; fix per "Likely fix" above, then green. Also run
   `DisposeAsync` afterwards and complete the transfer to finish cleanly.
5. **A write that completes successfully as it is cancelled.** Complete with
   `ERROR_SUCCESS` and full byte count after cancelling its token → the write
   surfaces `OperationCanceledException` (current behaviour,
   `ThrowIfCancellationRequested` after the await) and nothing leaks
   (`_inFlight` back to 0, dispose drains).

Optional, if cheap: a synchronous submit failure (`Submit` returns an error)
finishes the transfer at once and leaves `_inFlight` at 0.

### Step 4 — docs and cleanup

- Tick the WinUSB item here; this note is then complete — delete it (clipboard
  README) and remove its row from `docs/clipboard/todo.md`; point any
  reference at `git show <commit>:docs/clipboard/pod-disconnect-race-tests.md`.
- `src/Auris.Service/CLAUDE.md`: §15.6's "Also still to do" sentence (the
  `CancelIoEx` race), §22.3's bullet, §15.5's test counts and test list, and —
  if the bug is real — a line in §3.2 or §15.2 on why `Transfer.Cancel` checks
  `_closed`.
- Commit per root §10.4 (Conventional Commits, `fix(service):` if the bug was
  real, else `test(service):`), message via file and `git commit -F` (root §7).

### Step 5 — verification

- `dotnet build Auris.slnx` and `dotnet test Auris.slnx` in `Debug`,
  `Dev-Release` and `Release` (`-c`), all at 0 warnings. Counts as of
  2026-10-01 before this work: Service 327 / 317 / 276, Nexus 157 / 157 / 151,
  Virtual Pod 32 each.
- One real-Pod check that the refactor changed nothing (it touches the only
  native I/O path): plug in, pair, drag the Pod slider, mute tap, unplug,
  replug; then Device Manager Disable/Enable (the query-remove path). On a
  machine with an installed Service, either install a build containing the
  change, or `Stop-Service AurisService` (no elevation needed — Setup grants
  stop/start) and run `dotnet run --project src/Auris.Service` (Development
  identity: pipe `Auris.Service.Dev`, data `%LOCALAPPDATA%\Auris\dev`), then
  `Start-Service AurisService` afterwards. Expect in the log on unplug:
  `Pod <serial> transport closed on read: "ERROR_GEN_FAILURE" (31)`.

### Notes for a fresh machine

- Toolchain: .NET 10 SDK; CsWin32 is a package (`Microsoft.Windows.CsWin32`,
  version in `Directory.Packages.props`) — `NativeMethods.txt` in
  `src/Auris.Service/` lists the generated APIs; add an entry there if the
  seam needs one not yet generated.
- Shell gotchas from root CLAUDE.md §7: commit messages through a file with
  `git commit -F`, written UTF-8 **without** BOM.
- Nothing in this plan needs a Pod until step 5.
