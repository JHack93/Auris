# Debug & Test Sandbox

Mini-progetti isolati per testare singole funzionalità durante lo sviluppo, soprattutto quando la controparte (firmware, servizio) non esiste ancora o per debuggare in ambiente isolato una comunicazione specifica.

Esempi di utilizzo previsto:

- Test del solo protocollo USB verso il Pod, senza il servizio completo
- Test delle sole sottoscrizioni Core Audio, senza il Pod collegato
- Piccoli tool di ispezione (descriptor USB, pacchetti di comunicazione)

Progetti presenti:

- `Auris.VirtualPod/` + `Auris.VirtualPod.Client/` — un Pod virtuale che parla il protocollo reale con Auris Service tramite il debug bridge (vedi il README del progetto)
- `pod-display-bringup/` — porting quasi verbatim della demo vendor `amoled_flush_rgb` (Pico SDK/CMake, RP2350), per verificare che il pannello AMOLED funzioni sull'hardware fisico prima di costruirci sopra l'architettura firmware Auris-specific (vedi il README del progetto e `docs/clipboard/pod-firmware-brainstorm.md`)

Ogni mini-progetto vive nella propria sottocartella con un proprio README che ne spiega lo scopo. Questi progetti sono strumenti di sviluppo e non fanno parte della release dell'ecosistema.
