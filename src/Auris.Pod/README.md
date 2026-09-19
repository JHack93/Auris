# Auris Pod — Firmware

Firmware per il dispositivo custom **Auris Pod**, basato su Waveshare RP2350 Touch AMOLED 1.43".

- **Target**: RP2350 (Cortex-M33)
- **SDK**: Raspberry Pi Pico SDK (C/C++) + TinyUSB
- **Display**: controller AMOLED CO5300 (QSPI)
- **Touch**: controller capacitivo FT6146 (I2C)
- **Grafica**: LVGL

## Responsabilità

- UI on-device: area circolare centrale per toggle mute, slider ad arco per il volume
- Sincronizzazione dello stato (volume/mute) con Auris Service via USB
- Identificazione come dispositivo USB a classe vendor tramite **Microsoft OS 2.0 Descriptors**, per binding automatico a `winusb.sys` senza installazione di driver
- Serial number univoco nel descriptor USB per supportare più Pod contemporaneamente

## Stato

Primo progetto reale (non più un brick usa-e-getta). Architettura multicore confermata su hardware (2026-09-16). **Il display non è più rimandato** (2026-09-19): il pannello CO5300 è portato su bus PIO/DMA nel firmware reale (`src/display/`, `src/ui/`) e mostra una **schermata di debug** on-Pod — dieci righe di testo, senza LVGL, `CLAUDE.md` §4.9. Esiste perché cinque stati firmware diversi producono lo stesso osservabile dall'host (il Pod smette di emettere) e senza schermo sono indistinguibili; con lo schermo la Fase 6 della campagna duplex è passata (`docs/clipboard/pod-duplex-test-plan.md`).

**Touch e LVGL restano rimandati**: nessun widget tree esiste ancora. Al posto del tocco, Core 1 esegue un generatore di interazioni simulate che produce periodicamente le stesse sequenze semantiche (`ChangeStart`/delta/`ChangeEnd`) che produrrebbe un tocco reale, per esercitare l'intero percorso protocollo già ora. Dettagli architetturali completi: `CLAUDE.md` (in particolare §2 USB, §3 multicore, §4 display).

**Livello USB riscritto da zero il 2026-09-18** contro `CLAUDE.md` §2, sostituendo la vecchia forma composita a due interfacce (che Windows si rifiutava di avviare, `Code 10`): ora **una sola interfaccia vendor-class con quattro endpoint** — coppia Interrupt `0x01`/`0x81` (Control) e coppia Bulk `0x02`/`0x82` (Data, enumerata ma senza logica in v1) — un solo nodo in Gestione dispositivi. Il descriptor set MS OS 2.0 usa la forma *device* (feature direttamente sotto il Set Header) e calcola ogni lunghezza da costanti, mai da letterali. Implementazione di riferimento: `single-interface-dual-channel/` nel repository `JHack93/rp2350-winusb-composite`.

Poiché la classe vendor stock di TinyUSB raggiunge una sola coppia di endpoint per interfaccia, `CFG_TUD_VENDOR` è `0` e il firmware porta il proprio class driver, `src/auris_link.c` (`CLAUDE.md` §2.4).

> **Confermato su hardware reale il 2026-09-18**: un solo nodo con `USB\MS_COMP_WINUSB` e senza `USB\COMPOSITE`, instance ID derivato dal serial, quattro pipe su un unico handle WinUSB, handshake e traffico bracketed in entrambe le direzioni contro `tests/Auris.PodTestBench/`.

I tipi del protocollo (`generated/auris_protocol.h`) sono generati da `tools/protocol-gen/` — non modificarli a mano, rigenerare con `python tools/protocol-gen/generate.py` dopo aver cambiato lo schema.

### Build

Serve un vero ambiente Developer Command Prompt (non un singolo `cmd /c "A && B"` — vedi `CLAUDE.md` §7 per il motivo):

```bat
call "<ProgramFiles>\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat" x64
set PATH=<ProgramFiles>\xpack-arm-none-eabi-gcc-15.2.1-1.1\bin;<ProgramFiles>\RaspberryPi\picotool-2.3.1;%PATH%
cmake -G Ninja -S src\Auris.Pod -B src\Auris.Pod\build
cmake --build src\Auris.Pod\build
```

Produce `build\auris_pod.uf2`. Flash: tenere premuto BOOTSEL, collegare via USB, trascinare il file `.uf2` sull'unità di archiviazione di massa che appare — nessuna sonda SWD in uso (vedi `CLAUDE.md` §7).

### Verifica

Windows mette in cache il verdetto della ricerca driver per `(VID, PID, bcdDevice)`. `bcdDevice` è legato alla versione firmware (`src/pod_version.h`), quindi una build con versione nuova non eredita il verdetto di una vecchia — ma se si sta iterando sulla *stessa* versione, **svuotare la cache prima di riflashare** (`tools/clean-usb-cache.ps1 -Apply`, elevato, a dispositivo scollegato, nel repository di riferimento) invece di ruotare gli ID: ogni valore bruciato lascia dietro la propria voce in `usbflags` (`CLAUDE.md` §2.4).

1. Gestione dispositivi / `tools/show-usb-state.ps1`: **un solo nodo**, `Status: OK`, servizio `WINUSB`, con `USB\MS_COMP_WINUSB` fra i `CompatibleIds` e **senza** `USB\COMPOSITE` — nessun parent composito, nessun figlio `MI_00`/`MI_01`. L'instance ID deve derivare dal serial (`USB\VID_1209&PID_4155\<serial>`), non dalla topologia hub: un ID derivato dalla porta significa che l'enumerazione si è rotta prima di leggere il serial (`CLAUDE.md` §2.2).
2. `dotnet run --project tests/Auris.PodTestBench` — vedi il suo `README.md`: elenca i **quattro** pipe, conferma l'handshake e osserva il traffico simulato in arrivo.

Materiale di riferimento (datasheet, demo ufficiale Waveshare) mantenuto fuori dal repository in `<reference folder>`.
