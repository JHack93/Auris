Nexus size system overhaul — decided 2026-10-07, in progress
Belongs to: nexus §8.1 (tokens), §8.8 (icons), §8.10 (component/CSS rules); closes the nexus §13 item "Overhaul of the
app's whole size system".

## The goal (user)

Every UI measure in rem, px only for line thickness and very small details. Every rem value has at most one decimal.
No size in markup: not a single `style=` attribute in the app, no `width`/`height` on an `<svg>`, no `Size="…"` on
`Icon`. The look stays very similar to today, or better. Icons are sized by CSS, from a small selection of sizes.
Glyphs in circles stay centred, and stay centred when the root font size changes.

## How the app got here

The app was first written in px, icons included (`Icon`'s `Size` is a px-at-16 number, turned into
`Size/16` rem on the `<svg>`). It was then converted to rem by dividing every px value by 16, which left values like
`.21875rem` and `62.4375rem`; a 118.75% root then put most of them off whole pixels. Inventory at the start:
~70 distinct rem values, 103 `Size=` in 34 `.razor` files (14 sizes from 12 to 40), non-hairline px (19, 22, 26.125,
27, 28, 37.625, 38), `calc(1rem * 27 / 19)` on the Pod badge, one `style=` (trace panel's dragged size), `width`/
`height` on `AppLogo`'s and the Splash spinner's `<svg>`.

## Decisions

1. **Root 62.5% (10px).** The user cares about the outcome, not the root value, and it may be tuned at the end.
   At 10px, one-decimal rem is exactly a whole CSS pixel (0.1rem = 1px), so every value lands on the pixel grid and
   the scale keeps 1px precision. `body` sets the text size explicitly from a token. The root stays the one value
   that scales the whole UI.
2. **A circle is its glyph plus padding**, not a fixed width with a glyph centred inside: `.btn.icon-only` and the
   other round holders size themselves as `icon + 2 × padding`. The difference is even by construction, so the
   glyph is centred at any root size, and the circle follows the icon. Margins move an icon only where a labelled
   control needs it (the `--lift` rule stays).
3. **Icon sizes are tokens** (`--icon-*` in `tokens.css`), applied in CSS. Where a slot fixes an icon's size (round
   buttons, nav rail, titlebar, empty states, device preview, pills, rows), the slot's rule sizes its `svg`; an icon
   placed freely takes a size class (`.icon-xs` …). A component may derive its own size from a shared token
   (`calc(var(--icon-md) + .2rem)`) where it needs one step off the scale, never a free number.
4. **`Icon` and `AppLogo` lose their size parameter**; the `<svg>` carries a base `icon` class sized `1em` by
   default, so an unsized icon follows its text. The Splash spinner and the logo are sized in their stylesheets.
5. **The trace panel's dragged size** becomes custom properties set by `nexus.js` on the element and read by the
   stylesheet; the §8.10 exception for it is removed.
6. **A token scale** in `tokens.css` for spacing, font sizes, control heights, icons and radii; one-off values stay
   literal only where genuinely unique, still one decimal. The pill radius becomes a large round value.
7. **`MarkupRulesTests` enforces it**: fails on any `style=` in markup, `width`/`height` on an `<svg>` in markup, a
   `Size=` on `Icon`, rem with more than one decimal, px above 2.5. Each check proven on a planted violation.

## Steps

1. Baseline: Debug Nexus (`--devtools-port`) against a Development Service with Virtual Pods; CDP screenshots of
   every page, tab, dialog, banner, empty state, device-preview state, titlebar and rail (collapsed/expanded), both
   themes; a script dumping `getBoundingClientRect` and computed font size of every element, kept in the scratchpad.
2. Tokens and root; convert every stylesheet value (on-screen px today ÷ 10, rounded to the nearest pixel, checked
   against the baseline rather than by arithmetic alone).
3. Icons: the size tokens and slot rules, `Icon`/`AppLogo` without size, every `Size=` removed.
4. Circles as glyph + padding; re-centre the titlebar Back and bell, `.btn.icon-only` (Create Pod included),
   Reconnect, the Pod badge; drop the stopgap. Check centring over CDP at 10px and at another root size.
5. Trace panel size off the markup.
6. `MarkupRulesTests`.
7. Same screenshots and dump as step 1, compared pair by pair; the visibly different pairs shown to the user.
8. Docs §8.1/§8.8/§8.10 rewritten, the §13 item and this file deleted; changelog `[Unreleased]` entry.

## Progress

- [ ] 1 baseline
- [ ] 2 tokens and stylesheets
- [ ] 3 icons
- [ ] 4 circles
- [ ] 5 trace panel
- [ ] 6 tests
- [ ] 7 comparison
- [ ] 8 docs and changelog
