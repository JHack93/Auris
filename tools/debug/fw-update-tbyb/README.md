# fw-update-tbyb — spike for options B/C

Throwaway brick for the Pod firmware-update feasibility work (`docs/clipboard/nexus-firmware-update.md`, spike 2).
Delete it once its findings are written into that note.

**Question.** With the image budget (0–4 MB) split into two A/B slots, does the boot ROM give a new
try-before-you-buy (TBYB) image exactly one try and fall back to the old slot when it is not bought — **including
an image that hangs before it could accept any command**, which is the case option A cannot recover from without
the button? And does Auris still work from a slot, settings included?

**What it is.**

- `pt.json` — the partition table: A at 8 KB, B at 2 MB, 2040 KB each, both inside the 4 MB budget. Settings
  (`0xFF0000`) and the blob region stay unpartitioned. `build/pt.uf2` is generated from it.
- Four images from one `main.c`, each printing its tag every second over USB serial, with the partition the boot
  ROM started it from and the TBYB flags of this boot:
  `tbyb_old` (normal image, the firmware already installed), `tbyb_new` (TBYB, buys itself only on `b`),
  `tbyb_hang` (TBYB, hangs before USB), `tbyb_wd_hang` (TBYB, starts its own watchdog as Auris does, then hangs).
- Console keys (`console.ps1`): `b` buy, `u` reboot into the loader, `r` reboot, `s` read the settings region
  with a raw flash command, `x` read it through an XIP pointer as Auris does.
- Writes go through the round-2 client, `../fw-update-bootsel/PicobootClient`, which now takes `--slot <offset>
  <size>` (write at that flash offset) and `--update` (reboot with `FLASH_UPDATE` naming the slot).

**Expected, not yet confirmed.** The RP2350 datasheet (not in `<reference folder>`) is recalled as saying a
TBYB boot arms the watchdog for ~16.7 s, so a hung image is reset and, being unbought, skipped. Step 5 checks
that; step 6 checks the Auris-like case where the image replaces that watchdog with its own.

## Build

`cmake -G Ninja -S . -B build -DCMAKE_BUILD_TYPE=Release`, `cmake --build build`, then
`picotool partition create pt.json build\pt.uf2`, inside the `vcvarsall` environment (Pod §7). Also have a normal
Pod build at hand (`src/Auris.Pod/build-devrel/auris_pod.uf2`).

Below, `client` means `dotnet run -c Release --project ..\fw-update-bootsel\PicobootClient --`, and
`console` means `.\console.ps1` in a second terminal, left running.

## Steps

1. **Before.** On today's Auris, change **Language** and **Brightness**, close the panel. Note them.
2. **Transition to partitions.** Hold BOOTSEL, plug in. `picotool load build\pt.uf2`, `picotool reboot -u`,
   then `picotool partition info` — it should list A and B.
3. **Old image in A.** `client load build\tbyb_old.uf2 --slot 0x2000 0x1FE000`. Console: `[OLD] partition=0`.
   Press `s`, then `x`.
4. **Not bought → fallback.** `u`, then `client load build\tbyb_new.uf2 --slot 0x200000 0x1FE000 --update`.
   Console: `[NEW] partition=1 … buy_pending=1`. Do **not** press `b`; press `r`. Expect `[OLD] partition=0`.
5. **Bought → kept.** Same load again; on `[NEW]` press `b` (expect `explicit_buy -> 0`), then `r`, then unplug and
   replug. Expect `[NEW] partition=1` both times. From here B is the live slot, so the next writes go to A.
6. **Hang → fallback without the button.** `u`, `client load build\tbyb_hang.uf2 --slot 0x2000 0x1FE000 --update`.
   Wait up to 30 s, touching nothing. Expect `[NEW] partition=1` to come back by itself. Note the time it took.
7. **Own watchdog, then hang.** As step 6 with `tbyb_wd_hang.uf2`. Expect `[NEW]` back within a few seconds.
8. **Auris from a slot.** `u`, `client load <auris_pod.uf2> --slot 0x2000 0x1FE000 --update`. Look at the Pod:
   does it start, connect to Service, and show the Language and Brightness from step 1?
9. **Back to today's layout.** Hold BOOTSEL, plug in, `client load <auris_pod.uf2>` (no `--slot`: writing sector 0
   replaces the partition table). Auris runs, settings still those of step 1.

Recovery at any point: hold BOOTSEL while plugging in — the loader is in ROM, nothing here can reach it.

## Pass / fail

| Step | Pass | Records |
|---|---|---|
| 2 | `partition info` shows A and B at the offsets above | Its output |
| 3 | `[OLD] partition=0`; `s` shows the settings record (not all `ff`) | Both `s` and `x` lines — whether `x` matches `s`, differs, or faults |
| 4 | `[NEW] partition=1` with buy pending, then `[OLD] partition=0` after the reboot | The status lines |
| 5 | `explicit_buy -> 0`; `[NEW] partition=1` after reboot and after a power cycle | The status lines |
| 6 | `[NEW]` returns with no button | Seconds until it returned |
| 7 | `[NEW]` returns with no button | Seconds until it returned |
| 8 | Auris starts and reads its settings | What the Pod shows |
| 9 | Auris back at `0x0`, settings kept | What the Pod shows |

## Later rounds on the same brick

Results for all of them are in `docs/clipboard/nexus-firmware-update.md`.

- **Spike 3, migration through the loader alone**: `PicobootClient migrate build\pt.uf2 <image.uf2> --head-last
  [--update] [--stop-after pt|half]` writes the table, then the image into slot A, erasing the slot's first sector
  first and writing it last. `tbyb_old_hashed` (the same image with `pico_hash_binary`) was the hash comparison.
- **Settings reads from a slot**: keys `a` (print the QMI ATRANS windows) and `m` (map the last window one to one),
  then `x`.

Step 3's `x` and step 8 are the same question asked two ways: under a slot's address translation, does an XIP
pointer to `0xFF0000` still reach the settings region? If not, B/C also need Auris to read settings without XIP,
or with the translation window opened over the region, and that cost goes into the decision.
