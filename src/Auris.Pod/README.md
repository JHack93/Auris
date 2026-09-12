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

In sviluppo — fase di bring-up del display e della comunicazione USB.

Materiale di riferimento (datasheet, demo ufficiale Waveshare) mantenuto fuori dal repository in `Auris Docs/WaveShare Resources`.
