# 13. Open Items

Only what is still open. Closed items are deleted once their outcome is written into the chapter it belongs to.

- **App and package updates — live checks owed** ([§11.1–§11.3](11-updates.md)): a package update; the light variant's update path, including a sign-in during `/QUICK` (needs an older published light installer). An app update offered from a published release and applied from Nexus passed live (0.7.1-beta.1 → 0.7.2-beta.1, 2026-10-06).
- **Restart through the SCM** ([§10](10-settings-logs.md)): the restart-required prompt's Service path is unexercised on an installed build.
- **Window behaviour by hand**: resize/snap/maximise of the WPF chrome on the user's desktop, including a mixed-DPI one ([§3.5](03-lifecycle.md)).
- **Not yet reached by a UI pass**: a Release build's window seen by eye (verified structurally only: dev types absent from the binary); injection end to end on a real Pod; the `list-rejected` strip with a genuinely refused device.
- **Pods page visual treatment** has no mockup ([§12](12-design-reference.md)).
- **Overhaul of the app's whole size system** ([§8](08-theming.md)), a dedicated session. The current sizes are an accumulation of unrequested choices, not a design: rem values converted from old px values (three decimals, landing off whole pixels at the 118.75% root), icon sizes as px-at-16 `Size` numbers in markup that `Icon` writes onto the `<svg>` (so a circle's size lives in a stylesheet and its glyph's in a `.razor` file), and per-element centring fixes. Redesign it from scratch: one unit (rem) for every size, values rounded to at most one decimal, a small scale of sizes in `tokens.css` rather than one-off numbers, and every size — glyphs included — in CSS beside the element it belongs to. Then re-centre every glyph-in-a-circle (whole pixels, even difference, §8.10): the titlebar controls (Back and the bell are visibly off), the round `.btn.icon-only` buttons (38px around 26.125px; Create Pod 28.5px), Reconnect, and the Pod badge (now `calc(1rem * 27 / 19)`, a stopgap).
- **Dev-Release Nexus behaviour of its own** ([§7.4](07-release-variants.md)) — open on both sides.
