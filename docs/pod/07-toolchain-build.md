# 7. Toolchain & Build Environment

Verified working end-to-end (configure *and* build, not just configure) as of 2026-09-15, across every debug brick built since, and on a second machine 2026-10-02. Install locations are each developer's own; nothing in the repo names a machine's folders ([root §7](../../CLAUDE.md)).

- **Versions**: **pico-sdk 2.3.1** (cloned with submodules), **picotool 2.3.1** (prebuilt), **ARM GNU Toolchain 15.2.1** (xPack), validated together from a real from-scratch build; Visual Studio 2026 with the C++ x64 tools and a Windows 10/11 SDK, CMake and Ninja.
- **How each tool is found**, by the CMake build and by `tools/release/build-pod-release.ps1` alike:

  | Tool | Found through |
  |---|---|
  | pico-sdk | `PICO_SDK_PATH` (environment, or `-DPICO_SDK_PATH=`) — required, there is no fallback |
  | `arm-none-eabi-gcc` | `PATH`, or `PICO_TOOLCHAIN_PATH` (pico-sdk's own variable) |
  | `picotool` | `picotool_DIR` when it holds `picotool.exe`, else `PATH` |
  | `vcvarsall.bat` | `vswhere` (latest Visual Studio with the C++ x64 tools) |

  The release script refuses any version other than the three above.
- **picotool 2.3.1's CMake package hardcodes the executable** as a sibling unversioned `picotool\` folder beside its own: copy `picotool.exe` there.
- **Any RP2350/pico-sdk CMake build needs a real Developer Command Prompt environment (`vcvarsall.bat`)**, not just `cl.exe` on `PATH` — `vcvarsall.bat` wires up `rc.exe`/`link.exe`/`INCLUDE`/`LIB` for the *host*-side tools pico-sdk builds for itself (`pioasm`, `elf2uf2` — these run on the PC, a separate requirement from the ARM cross-compiler). Must run as a real multi-line script, not a one-line `cmd /c "A && B && C"` — `%PATH%` inside a single command line expands once, up front, silently discarding `vcvarsall.bat`'s additions if the ARM toolchain is layered on in the same line:

  ```bat
  @echo off
  call "<Visual Studio>\VC\Auxiliary\Build\vcvarsall.bat" x64
  set PATH=<arm-none-eabi-gcc>\bin;<picotool>;%PATH%
  cmake -G Ninja -S "<project dir>" -B "<project dir>\build"
  cmake --build "<project dir>\build"
  ```

- **Reading the vendor PDFs**: pypdf works (it is how the panel's native 60 Hz refresh was confirmed from `AMOLED Display datasheet.pdf`). Reference material is Waveshare's published material for the board ([root §6](../root/06-repository-structure.md) says where to get it).
- Flashing: BOOTSEL drag-and-drop (`.uf2`) throughout — no SWD probe, no UART wiring exists yet (user's call, revisit only if bring-up genuinely gets stuck without it; [§3.5](03-multicore.md) already flags this blocks proper dual-core SWD debugging).
- Repo convention: throwaway hardware-bring-up "bricks" live under `tools/debug/`, one folder per topic, each a standalone CMake target with its own `README.md` stating what it proves and its pass/fail criteria while the question is open. Once its finding is written into the owning chapter, the brick may be deleted — but **keep a working reference implementation where the knowledge is arithmetic or byte-level** ([§2](02-usb-transport.md): the USB knowledge was lost once because a working brick was deleted after its prose write-up). Throwaway bricks are not reverted or cleaned up unless asked.
- **LVGL 8.4.0 is vendored in-repo** at `src/Auris.Pod/lib/lvgl/` ([§4.4](04-display-rendering.md), and `lib/lvgl/README.auris.md` for provenance). Upstream's own CMake is not used; `CMakeLists.txt` builds the same file list minus the examples and demos targets, which fail on the now-empty globs. No other new toolchain requirement — the icon-font pipeline's Node and `fonttools` (`tools/icon-gen/README.md`) are developer tools, not build dependencies, since generated output is committed.
- **The real project** lives at `src/Auris.Pod/` (not a brick — this one stays). Its USB layer was rebuilt against [§2](02-usb-transport.md) on 2026-09-18 (`src/usb_descriptors.c`, `src/auris_link.c`, `src/control_link.c`, `src/pod_version.h`); the [§3](03-multicore.md) multicore code predates that and was kept. It builds, and the emitted descriptor bytes were checked in the linked binary with `arm-none-eabi-objdump` rather than trusted to the static assert — the previous defect was precisely a set of inner lengths that compensated each other so the total-size assert passed. **Confirmed on hardware 2026-09-18** (enumeration, WinUSB binding, four pipes, handshake and bracketed traffic both directions). The display layer was added 2026-09-19 (`src/display/`, `src/ui/` — [§4.9](04-display-rendering.md)), LVGL and touch 2026-09-20 ([§4.10](04-display-rendering.md), [§5](05-touch-interaction.md)), all hardware-confirmed. The storage layer was added and hardware-validated 2026-09-20 (`src/storage/`, `src/pod_settings.*`, `boards/`, `cmake/check_image_bounds.cmake` — [§9.3](09-runtime-tunables.md) through [§9.5](09-runtime-tunables.md)), including persistence across a power cycle and a firmware update. Its temporary harnesses have been deleted. The interaction simulator that stood in for them was removed on 2026-09-19 when the duplex campaign closed (`src/core1/core1_main.c` is what remains: screen tick, watchdog beat, injection replay). Protocol types (`generated/auris_protocol.h`) are generated by `tools/protocol-gen/`, not hand-written ([root §5.4](../root/05-interoperability.md)) — see that tool's own `README.md`. The Pod test bench drives and observes real hardware without Service ([§11](11-test-bench.md)).

## 7.1 Releases (added 2026-09-25)

Firmware is released on GitHub on its own, apart from the PC-side release ([setup §1](../../src/Auris.Setup/CLAUDE.md)–[§2](../setup/02-versioning.md)):

- **Version**: `src/pod_version.h` is the one source, and it stays a plain `Major.Minor.Patch` — it is what the Pod reports in its `Handshake`, whose three bytes carry no pre-release marker ([service §16.2](../service/16-pod-protocol.md)). A suffix exists **only on GitHub**: from 1.0.0 a release is final by default (user, 2026-12-05), and an optional beta adds "beta.N" to tell successive builds of one version apart.
- **Release**: tag `pod-v<version>` (the prefix keeps it apart from the app's `v<version>` tags), never marked Latest (that label is the PC software's), carrying the normal image `Auris.Pod-<version>.uf2` only; a beta is tagged `pod-v<version>-beta.<N>`, a GitHub pre-release, with `Auris.Pod-<version>-beta.<N>.uf2`, and a version's final release outranks its betas in Auris Nexus. Like the PC software's releases ([setup §2](../setup/02-versioning.md)), with one `SHA256SUMS.txt` and `THIRD-PARTY-NOTICES.md` (copied from `src/Auris.Pod/THIRD-PARTY-NOTICES.md`; the bundled components' licences ask for their notices to travel with the binary). A change in what the firmware links (a new library, a toolchain or SDK bump) updates that file in the same change. Flashed by BOOTSEL drag-and-drop, as in development. A `-Local` build also builds the Dev-Release (`Auris.Pod-<version>-dev-local.uf2`, developer tools compiled in, §7.2), the only way to get one after 1.0.0-beta.1 (user, 2026-10-17). Every release up to 1.1.0 was published as a beta; `pod-v1.0.0-beta.1` and `pod-v1.1.0-beta.1` were renamed in place to the final `pod-v1.0.0` and `pod-v1.1.0` on 2026-12-05 (same images, file names without the suffix; the firmware never carried it). Releases from 0.7.0 to 1.0.0 carried both variants as `…-beta.<N>.uf2` and `…-dev-beta.<N>.uf2`; up to 0.6.0 only the Dev-Release was published, under its own `pod-v<version>-dev-beta.<N>` tag — Auris Nexus still reads those, since it finds a variant by the image's name ([nexus §11](../nexus/11-updates.md)).
- **Changelog (2026-09-29)**: `CHANGELOG.md` beside this file, one section per firmware version, naming the GitHub
  release that ships it; written for users. The release script takes the version's section as the release notes and
  refuses to build without one ([setup §8](../setup/08-release-pipeline.md)).
- **Build**: `tools/release/build-pod-release.ps1` (`-Beta <N>` for a beta) — a clean Release build in `artifacts/pod-release/<label>/` (the developer's `build/` is never used), with the §7 toolchain setup and its log kept beside the image. `-Publish` creates the release from pushed, clean `HEAD`; `-Replace` rebuilds an existing one in place. Refuses a tag that already exists. `-Local` (instead of a release) builds the same into `artifacts/pod-release/<version>-local/` without the changelog and GitHub checks, and can never publish: the way to test the script and the toolchain. Outward-facing, so run only on the user's go-ahead, after the built image has been flashed and checked.

## 7.2 Build Variants (added 2026-09-28)

Three builds, mirroring the PC side's ([service §18.3](../service/18-release-variants.md)):

| Build | Optimisation | Developer tools | Clock | Where |
|---|---|---|---|---|
| **Debug** | `-O0` | in | 220 MHz | `src/Auris.Pod/build/`, the default for an unconfigured folder |
| **Dev-Release** | Release | in | 220 MHz | `src/Auris.Pod/build-devrel/` locally; `build-pod-release.ps1`, beside the Release image |
| **Release** | Release | **compiled out** | 220 MHz | `build-pod-release.ps1`, in `artifacts/pod-release/` |

- **Clock**: `POD_SYS_CLK_MHZ`, project-wide, with the PLL and voltage it implies in the board
  header (`boards/waveshare_rp2350_touch_amoled_143.h`). **Every build runs at 220 MHz at 1.15 V**, above the
  RP2350's rated 150 MHz: adopted for dev builds 2026-09-28, confirmed stable over long use and extended to the
  normal release 2026-10-08 (user's decision). 150 and 200 MHz stay defined for comparison; the release script
  passes the clock explicitly. The display bus divider is always a whole number, rounded up, so the bus is
  55 MHz at 220 (75 at 150). Measured: frames about 28% faster than at 150 MHz, benchmark peak +1.9 °C. If it
  ever falters, 1.20 V is the next regulator step. Measurements: [§6.6](06-execution-budget.md).

- **The version is read when a build folder is configured**, not at every build (`CMakeLists.txt` reads
  `src/pod_version.h` with `file(STRINGS)`). A local folder configured before a version bump keeps stamping the old
  version into the image's identity, and a firmware update from it is refused as a version mismatch (found
  2026-10-14: `build-devrel/` built 0.11.0 under 0.12.0 sources). Reconfigure it after a bump (`cmake -S . -B
  build-devrel`). The release script is immune, since it configures fresh folders every run.
- **`POD_DEV_TOOLS`** is the one switch: on by default in Debug, off otherwise; the release script always passes
  it explicitly, so a stale cache never decides it. With it off, no developer code is linked (checked with
  `nm`). Today it carries the render benchmark ([§6.6](06-execution-budget.md)) and the handling of injection (`SetVolume`/`SetMute`,
  [service §16.1](../service/16-pod-protocol.md)), which a Release Pod drops; the developer tools ([§4.9](04-display-rendering.md)) and every counter it reads are behind it too.
- **The PC is told the build**: `POD_BUILD_TYPE_ID` (`CMakeLists.txt`) is 0 for Release, 1 for Dev-Release, 2 for Debug, and
  follows `POD_DEV_TOOLS`, not the optimisation — a build without the developer tools is Release to the PC, since that is what
  it gates on. The Pod sends it in its `Handshake` and declares it as binary info ([§10.8](10-firmware-update.md)); updates keep it and
  only Auris Pod Creator changes it ([root §5.7](../root/05-interoperability.md)).
- **Debug is `-O0`, not pico-sdk's `-Og`, and pico-sdk's Release default is overridden** — an unconfigured
  folder used to come out as Release silently. `-O0` pays off only with a debugger, and there is no SWD probe
  yet (§7), so **hardware tests and benchmarks run on the Dev-Release** until one exists (user, 2026-09-28).
  Debug is kept building for then; `-Og` or per-file `-O0` are the fallbacks if `-O0` proves too slow for some
  timing.
- **No debug channel over USB**, considered and declined the same day: a separate interface would make the
  device composite in Debug only ([§2.1](02-usb-transport.md)), and logging on the Bulk pair bends [§2.3](02-usb-transport.md)'s exclusivity. RTT through a
  probe is the intended path when there is one ([§6.6](06-execution-budget.md)).
