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

Primo progetto reale (non più un brick usa-e-getta). Architettura multicore funzionante end-to-end; display/touch/LVGL reali rimandati (vedi `CLAUDE.md` §1). Al posto del tocco, Core 1 esegue un generatore di interazioni simulate che produce periodicamente le stesse sequenze semantiche (`ChangeStart`/delta/`ChangeEnd`) che produrrebbe un tocco reale, per esercitare l'intero percorso protocollo già ora. Dettagli architetturali completi: `CLAUDE.md` (in particolare §2 USB, §3 multicore).

> ⚠️ **Il livello USB di questo progetto è rotto e superato (2026-09-18).** Implementa la vecchia forma composita a due interfacce *e* contiene un difetto nelle lunghezze annidate del descriptor MS OS 2.0: Windows enumera il dispositivo ma si rifiuta di avviarlo (`Code 10`). La forma corretta — **una sola interfaccia vendor-class con quattro endpoint**, una coppia Interrupt (Control) e una Bulk (Data), un solo nodo in Gestione dispositivi — è specificata in `CLAUDE.md` §2 e confermata su hardware reale. La sostituzione è un lavoro pianificato per una sessione dedicata: va riscritto contro §2, non corretto a pezzi. Implementazioni di riferimento funzionanti: repository `JHack93/rp2350-winusb-composite`.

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

Non verificabile allo stato attuale: il firmware non supera l'avvio su Windows (vedi l'avviso in "Stato"). Una volta riscritto il livello USB contro `CLAUDE.md` §2, la verifica attesa è:

1. Gestione dispositivi: **un solo nodo**, `Status: OK`, servizio `WINUSB`, con `USB\MS_COMP_WINUSB` fra i `CompatibleIds` — nessun parent composito e nessun figlio `MI_00`/`MI_01`.
2. `dotnet run --project tests/Auris.PodTestBench` — vedi il suo `README.md`: conferma l'handshake e osserva il traffico simulato in arrivo.

Materiale di riferimento (datasheet, demo ufficiale Waveshare) mantenuto fuori dal repository in `<reference folder>`.
