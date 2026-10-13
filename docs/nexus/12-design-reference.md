# 12. Design Reference

Mockup canvas (rough fidelity by design — not to be polished further, per instruction): **https://claude.ai/artifact/JkKSH95MRgwULPzH718oAd**

30 artboards (2026-09-22), every screen/state in light and dark (theme switched by a `theme` prop per artboard, same markup). **They were the source of truth while there was no application yet**, the base the GUI was built from. Now that it runs, the app and [§8](08-theming.md) are the reference; the canvas is where the design started, not a specification kept in step, so a later change is not drawn back into it, nor listed here (user, 2026-10-13).

- **Normal-release screens**: Dashboard, Pods (built without a mockup; the running screen is the reference), Sound Cards, Settings, Pod Detail (General/Pairing/Firmware), Sound Card Detail, the startup splash.
- **Dev-Release-only**: Pod Detail's Debug tab, the Settings Developer Tools variant, the trace terminal bottom-docked, right-docked and undocked.
- **Conventions shown in the markup**: token architecture, frameless titlebar and hover-expanding nav rail ([§8.7](08-theming.md)'s written motion values win if a preview disagrees), device preview, width cap and scrollbars.
