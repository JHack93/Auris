# 12. Design Reference

Mockup canvas (rough fidelity by design — not to be polished further, per instruction): **https://claude.ai/artifact/JkKSH95MRgwULPzH718oAd**

30 artboards (2026-09-22), every screen/state in light and dark (theme switched by a `theme` prop per artboard, same markup). The canvas, not this document, is the source of truth for exact colours, spacing and visual detail — **except where the app has since diverged**, listed below; then the code and [§8](08-theming.md) win.

- **Normal-release screens**: Dashboard, Pods (built without a mockup; the running screen is the reference), Sound Cards, Settings, Pod Detail (General/Pairing/Firmware), Sound Card Detail, the startup splash.
- **Dev-Release-only**: Pod Detail's Debug tab, the Settings Developer Tools variant, the trace terminal bottom-docked, right-docked and undocked.
- **Conventions shown in the markup**: token architecture, frameless titlebar and hover-expanding nav rail ([§8.7](08-theming.md)'s written motion values win if a preview disagrees), device preview, width cap and scrollbars.

**Stale in the canvas** (not redrawn): the palette (the app moved to neutral greys, [§8.3](08-theming.md)); Sound Card Detail is one page (the app splits General/Pairing tabs); the undocked trace terminal is drawn floating inside the main window (it is a real window); `drop-pod`'s placement on the Debug tab is not drawn; nor is the tunables editor as rebuilt for the Bulk transfer (groups, adopted / not-delivered chips, Reset all, [§7.2](07-release-variants.md)); the Info page, notifications and update prompt are not drawn.
