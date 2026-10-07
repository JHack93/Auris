Create Pod icon and bigger icons in round buttons — decided 2026-10-07, not built
Belongs to: nexus §8.8 (icons), §8.10 (component rules); nexus §11 (Create Pod button).

Everything needed to build it without the mockups (they were inline widgets, not kept).

## Decided with the user

1. **Every round icon-only button** (`.btn.icon-only`) gets a bigger icon: **26 px on screen**. Today they draw at
   19 px (`Size="16"`; Nexus's root is 118.75%, so `Size` × 1.1875 = px on screen). → `Size="22"` (26.125 px).
2. **The Create Pod icon** is redrawn and drawn at **28 px on screen** in its round button, because its viewBox is
   larger (below), so its Pod ring lands at about the size of the other icons' 26 px. → `Size="24"` (28.5 px).
3. The current `CreatePod` glyph (Pod + plus at the bottom right) is dropped: the plus reads poorly and means
   "add", not "create".

## The new glyph

- **The Pod glyph unchanged and centred** on (12, 12), as `OnePod`: `<circle cx="12" cy="12" r="8.75"/>` plus the
  arc `<path d="M8.46 15.54A5 5 0 1 1 15.54 15.54"/>`, stroke 1.5, round caps.
- **Two filled sparkles** (four-point stars with concave sides) laid **over** the ring, top right. The ring and arc
  are **carved away around them** with an even gap, as Fluent's sparkle variants do (the user's references: Fluent
  "crop sparkle", "circle sparkle", "history/clock sparkle", "broom sparkle").
- **Placement rule:** the midpoint between the two sparkles lies on the **45° radius** from the Pod's centre
  (towards the top right), at distance R = 8.6 from (12, 12): midpoint (18.08, 5.92). The two sit on either side of
  that radius, T = 3.9 from the midpoint along the perpendicular. Chosen variant ("option 2", top-right, big
  counter-clockwise): the **big** one is the upper-left of the pair, the **small** one the lower-right.
  - big: centre (15.32, 3.16), radius 4.5
  - small: centre (20.84, 8.68), radius 2.3
- **Sparkle shape:** for centre (x, y) and radius s, with q = 0.16 × s, four quadratic curves through the four tips:
  `M x,y-s Q x+q,y-q x+s,y Q x+q,y+q x,y+s Q x-q,y+q x-s,y Q x-q,y-q x,y-s Z`, filled, plus a 0.6 stroke in the same
  colour with round joins (softens the tips). Both paths, ready:
  ```
  M15.32 -1.34Q16.04 2.44 19.82 3.16Q16.04 3.88 15.32 7.66Q14.6 3.88 10.82 3.16Q14.6 2.44 15.32 -1.34Z
  M20.84 6.38Q21.21 8.31 23.14 8.68Q21.21 9.04 20.84 10.98Q20.47 9.04 18.54 8.68Q20.47 8.31 20.84 6.38Z
  ```
- **The carve:** a mask over the Pod's strokes — white everywhere, the two sparkle paths in black with a **3.4
  stroke** (round joins), so the ring stops ~1.4 short of each sparkle's outline. Then the sparkles on top.
- **viewBox `-1.75 -1.75 27.5 27.5`:** grown evenly around (12, 12) until the big sparkle's top tip (y −1.34, −1.64
  with its stroke) fits, rounded out to a quarter unit. Rejected: re-centring the whole drawing in a 24 box (the
  user disliked the off-centre Pod); clipping at 24 (the big sparkle's tip was cut).
- Rejected placements: sparkles on opposite corners; three sparkles (no room); the small sparkle straight above or
  beside the big one (not like the references — hence the 45° midpoint rule).

Reference markup (as mocked, `currentColor`; the mask id must be unique per instance in the page):
```html
<svg viewBox="-1.75 -1.75 27.5 27.5" fill="none">
  <defs><mask id="ID" maskUnits="userSpaceOnUse" x="-6" y="-6" width="36" height="36">
    <rect x="-6" y="-6" width="36" height="36" fill="#fff"/>
    <path d="SPARKLES" fill="#000" stroke="#000" stroke-width="3.4" stroke-linejoin="round"/>
  </mask></defs>
  <g mask="url(#ID)" stroke="currentColor" stroke-width="1.5" stroke-linecap="round">
    <circle cx="12" cy="12" r="8.75"/><path d="M8.46 15.54A5 5 0 1 1 15.54 15.54"/>
  </g>
  <path d="SPARKLES" fill="currentColor" stroke="currentColor" stroke-width="0.6" stroke-linejoin="round"/>
</svg>
```

## Work

1. `Components/Icons/FluentIconSet.cs`: replace `CreatePodGlyph`. Every glyph today has a fixed `0 0 24 24` (or
   20) viewBox (`Fill(grid, …)`, `Stroke(width, …)` → `IconGlyph(ViewBox, Paint, Markup, StrokeWidth, Spins)`), so
   add a way to give one glyph its own viewBox. The sparkles need `fill="currentColor"` on their own path, since a
   Stroke glyph's `<svg>` sets `fill="none"`. Comment the glyph as "our own drawing" like `OnePod`, citing the
   placement rule.
2. **Mask ids:** `Components/Icon.razor` renders the glyph markup as is; with the same id twice on a page (Dashboard
   + a toast), `url(#id)` resolves to the first — harmless while identical, but invalid HTML. Prefer a per-instance
   id (e.g. the Icon component substitutes a placeholder in the markup with a fresh id).
3. Sizes, every `btn icon-only` (inventory 2026-10-07):
   - `Pages/PodsPage.razor` — Rescan `16`, Create Pod `16` → 22 and 24
   - `Pages/Dashboard.razor`, `Pages/SoundCardsPage.razor` — Rescan `16` → 22
   - `Pages/PodTabs/GeneralTab.razor`, `Pages/CardTabs/CardGeneralTab.razor` — OpenDetail `16` → 22
   - `Pages/PodTabs/GitHubSignIn.razor` — Copy/Saved `15` → 22?
   - `Pages/PodDetailPage.razor` — Reconnect `17`, in a pill-high `.reconnect` circle (`PodDetailPage.razor.css`,
     `aspect-ratio: 1`, its size follows the icon): check it still fits the status pill row, and its comment about
     17 → 20.19 px being chosen to centre. Decide with the user whether it follows.
4. **Centring caveat** (`.btn.icon-only` comment in `wwwroot/css/app.css`): the button is 2rem = 38 px and the
   glyph centres on whole pixels. 22 → 26.125 px is fine; 24 → 28.5 px lands on a half pixel and may sit off-centre
   — look at it, and if it does, consider a fractional size (`Size` is an `int` today) or 23/25.
5. Verify by looking (root CLAUDE.md §7, nexus index): Debug Nexus with `--devtools-port`, screenshots of the Pods
   header, Dashboard, Sound Cards, a Pod's General tab and status row, a card's General tab, the GitHub sign-in
   panel; light and dark theme.
6. Docs: nexus §8.8 (the new glyph, its own viewBox, the size of round-button icons); nexus §11 if it names the
   icon. Changelog (`CHANGELOG.md` `[Unreleased]`, Changed): the new Create Pod icon and bigger icons in round
   buttons. Then delete this file (ask first, per the clipboard rules).
