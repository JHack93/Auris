# Debug & Test Sandbox

Mini-progetti isolati per testare singole funzionalità durante lo sviluppo, soprattutto quando la controparte (firmware, servizio) non esiste ancora o per debuggare in ambiente isolato una comunicazione specifica.

Esempi di utilizzo previsto:

- Test del solo protocollo USB verso il Pod, senza il servizio completo
- Test delle sole sottoscrizioni Core Audio, senza il Pod collegato
- Piccoli tool di ispezione (descriptor USB, pacchetti di comunicazione)

Progetti presenti:

- `Auris.VirtualPod/` + `Auris.VirtualPod.Client/` — un Pod virtuale che parla il protocollo reale con Auris Service tramite il debug bridge (vedi il README del progetto)

Ogni mini-progetto vive nella propria sottocartella con un proprio README che ne spiega lo scopo. Questi progetti sono strumenti di sviluppo e non fanno parte della release dell'ecosistema.

I bricks RP2350 per il bring-up del display Pod (`pod-display-bringup`, `pod-display-lvgl`, `pod-display-antitear`) sono stati rimossi (2026-09-16) una volta che i risultati sono stati riportati in `docs/clipboard/pod-firmware-brainstorm.md` e `docs/clipboard/pod-display-rendering.md` — erano porting quasi verbatim di demo vendor senza valore proprio una volta estratto l'apprendimento, non codice da mantenere.

Stesso giorno, anche `pod-multicore-bench/` (firmware originale, non porting vendor, per imparare il multicore su questa scheda) è stato rimosso una volta riportati i risultati in `docs/clipboard/pod-multicore-interop.md` ("Validated on real hardware") e `docs/clipboard/pod-usb-stack.md`. I `bsp/`/`lv_port/` che vendorizzava restano recuperabili da git history al commit `9a9471b^` (lo stesso da cui erano stati presi, via `git archive`, invece di essere rivendorizzati da zero).

`pod-usb-winusb-bench/` (firmware RP2350 originale per testare il *trasporto* USB: enumerazione vendor-class con MS OS 2.0/WinUSB driverless, loopback sugli endpoint Interrupt, più un client host C# via P/Invoke diretto su WinUSB) è stato rimosso (2026-09-17) una volta che i risultati — inclusa la scoperta hardware-confirmed che serve un device composito a 2 interfacce per il binding driverless — sono stati riportati in `docs/clipboard/pod-usb-stack.md` e in `src/Auris.Pod/CLAUDE.md` §2.
