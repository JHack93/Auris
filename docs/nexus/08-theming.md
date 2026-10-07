# 8. Theming and Visual Language

## 8.1 Token Architecture

`wwwroot/css/tokens.css` owns the **semantic theme variables** — colours, the root size, the type scale (`--text-*`), the spacing scale (`--space-*`), the shared sizes (radii, icon and logo sizes, the device preview, content widths) and the motion scale (§8.7) — as custom properties named for their role, never their value. Every stylesheet consumes `var(--token)`; none contains a raw colour. Every font size is a `--text-*` step and every gap, padding and margin a `--space-*` step, so one edit changes the whole app's rhythm; a genuinely one-off size (the GitHub device code, the bell's count, a negative margin) stays a one-decimal literal beside its element. The spacing steps are even pixels, named by half their pixel count (`--space-4` is 8px), so a padding round a glyph keeps it centred (§8.10). Both scales were set 2026-10-07 from the values then in use, each moved to its nearest step (most by 1px).

**Two layers** (user, 2026-09-24): **`wwwroot/css/app.css` keeps every general style** — the shared vocabulary (`.card`, `.pill`, `.row`, `.btn`, `.seg`, …), page structure, and a small set of layout/text utilities (`.grow`, `.fill`, `.mt-lg`, `.item-title`, …) — because those change the whole app's look in one edit. A component's `.razor.css` holds **only what is specific to that component and cannot be generalised**. When in doubt, it is general.

## 8.2 Light / Dark / Match-OS

Three modes, Match OS the default: reads `prefers-color-scheme` at startup and stays subscribed to its change event (not polled) unless the user set an explicit override (local setting, [§10](10-settings-logs.md)). Applied via a `data-theme` attribute on the root element, selecting between two token blocks. The splash attaches before the local settings store has loaded, so it reads the saved choice straight from the file (`LocalSettingsStore.Peek`, as the UI language does) — the store's default would show Match OS to a user who chose Light.

## 8.3 Palette

Darkly-like principles, not a copy. Every background, surface, border and text token is a **pure neutral grey (R = G = B)** in both themes; saturated colour is reserved for a small semantic set, only on small details.

| Token | Light | Dark |
|---|---|---|
| `--bg` | `#f4f4f4` | `#0f0f0f` |
| `--surface` | `#ffffff` | `#1a1a1a` |
| `--surface-2` | `#ebebeb` | `#242424` |
| `--border` | `#e0e0e0` | `#2c2c2c` |
| `--window-edge` | `#bcbcbc` | `#2c2c2c` |
| `--text` | `#1a1a1a` | `#f2f2f2` |
| `--text-muted` | `#666666` | `#9e9e9e` |
| `--text-faint` | `#9a9a9a` | `#6e6e6e` |

Semantic set (each with a `-bg` tint at ~15%, same in both themes): `--primary` `#3d6fb6` — the action and the chosen option (primary button, toggle, radio, focus ring, a selected row's edge, the volume arc); `--secondary` `#6c6c6c`; `--info` `#3a9bd9` — live or under way (handshaking, the trace's live markers); `--success` `#2fb872`; `--warning` `#e2992f`; `--danger` `#e5555c`; plus the separate `--dev` marker. **Where you are is neutral**: the active nav item, tab and icon-link are a grey fill in the text colour. There is no `--accent`. Radii: `--radius-card` for cards and panels, `--radius-pill` for every control, row, chip and note — no in-between radius. A dropdown's open list is drawn by Nexus (`appearance: base-select`, `app.css`), not Windows. Brand colours (`--brand-*`) are the logo's, identical in both themes.

## 8.4 Typography

`"Segoe UI Variable Display", "Segoe UI", system-ui, -apple-system, sans-serif` — Windows 11's native system font, so the app feels native and avoids the generic Inter/Roboto look. Segoe UI reads about a pixel low when centred by its box (see [§8.10](#810-blazor-component-and-css-rules)'s centring rule).

## 8.5 Component Language

Rounded/pill-first: status badges, buttons, the nav's active item and the titlebar's controls are pill or circle shaped. **Icon-only where space is limited** (Dashboard cards, titlebar), the word as a native `title` tooltip; worded badges where there is room (Pod Detail header) — never the other way around. The nav rail follows the same pattern: icon-only at rest, labels on hover.

**The rail collapses when the pointer leaves the window from it.** WebView2 does not reliably report that leave (across the resize border, on a fast move, or when another window comes over it), so the CSS hover stuck. While the rail is expanded, and only then, the page tells the host (`rail-open`/`rail-closed`, `nexus.js` `aurisPointer`) and `Hosting/PointerAwayWatcher.cs` checks at 20 Hz which window is under the cursor; once it is not Nexus, the page is marked `pointer-away` (excluded by the rail's hover rules) until the pointer returns. This timer is [root §4.1](../../CLAUDE.md)'s sanctioned UI-hover exception; a low-level mouse hook was rejected (up to 1 kHz of callbacks, and a stalled Nexus would stall the pointer system-wide). The rail overlays the page from a fixed slot; it never pushes the page sideways.

## 8.6 Device-Preview Container

Every Pod card (and the detail headers) contains a fixed round bezel proportioned like the Pod's 1.43" AMOLED: an icon, a value, and when connected an SVG arc slider shaped like the Pod's own (270°, open at the bottom, filling from bottom-left over the top; sweep via `stroke-dasharray`), with the mute icon in the centre. The data behind it is real and live: `pair-status`/`pair-changed` carry volume, mute and `IsChangeInProgress`, covering every change origin except the live intermediate ticks of a Pod-touch gesture, which resolve to the final value on release (Service's echo suppression, [service §3.6](../service/03-macro-architecture.md) — deliberate). Only the *rendering technique* is a placeholder for a possible future literal device render, which is why the container is a stable component boundary. Degraded states (audio unavailable, orphaned, incompatible) get a dimmed variant of the same frame; a paired Pod whose card is present but not yet live is not "no card", and a disconnected Pod is not "waiting"; output cards show a speaker. An unpaired Pod's preview shows "+" only where it is a shortcut to pairing (Dashboard, `PairShortcut`); elsewhere it shows `IconName.Unpaired`.

## 8.7 Motion

**Animation is a first-class requirement**, not polish. `tokens.css` carries a duration and easing scale (`--dur-*`, `--ease-*`), kept to what the mockups imply. Reference: the nav rail's width transitions over `.26s cubic-bezier(.4,0,.2,1)` and each label's opacity over `.14s ease` with an `.18s` delay — growth first, then reveal, never a snap.

## 8.8 Iconography

**Fluent UI System Icons, Regular style**, fitting the Segoe/Windows-native direction. Paths embedded in code (`Components/Icons/FluentIconSet.cs`, MIT notice in `FLUENT-ICONS-LICENSE.txt` beside it) — no runtime package, no CDN, works offline.

- **Names are meanings, not shapes.** `IconName` lists what an icon means where used (`Pod`, `Offline`, `ServiceDisconnected`, `Error`, `NotFound`, `Link`, …). Two names may share a drawing and each stays its own name. A typo is a compile error.
- **Swappable.** A set implements `IIconSet` and supplies every name; each glyph declares its grid (24, or 20 where Fluent only publishes that), filled or stroked, and whether it spins. Registered once in `AddNexusUi`; `Components/Icon.razor` draws it in `currentColor`. `IconSetTests` fails when a set misses a name or a glyph paints its own colour.
- **Our own glyphs** where Fluent has nothing, drawn to its 1.5 line: the Pod (round screen with the arc, open at the bottom), two Pods (nav rail and empty states), Create Pod, and the handshaking spinner.
- **Create Pod** is the Pod, unchanged and centred, with two filled sparkles over its top right and the ring carved away around them by a mask, as Fluent's sparkle variants do. The sparkles' midpoint lies on the 45° radius, the big one upper left, the small one lower right (a plus at the bottom right was dropped: it reads poorly and means "add"). It is the one glyph with its own viewBox, `-1.75 -1.75 27.5 27.5`, grown evenly around the Pod until the big sparkle's tip fits; re-centring the drawing in a 24 box put the Pod off-centre, and clipping at 24 cut the tip. A glyph writes `IconGlyph.IdToken` where it needs an element id, and `Icon` swaps in an id of its own per instance, so two copies on a page never share a mask id.
- **Sizes are CSS classes, never markup.** Every `Icon` carries one size class, each a `--icon-*` token in `tokens.css` and an even number of pixels: `icon-2xs` 1.4rem (window controls, dismiss), `icon-xs` 1.6 (inline notes, pills, chevrons, small links), `icon-sm` 1.8 (labelled buttons, icon links), `icon-md` 2.0 (rows, avatars, search, Reconnect), `icon-lg` 2.2 (nav rail, bell, device preview), `icon-xl` 2.4 (the device preview's "+" and warning, Create Pod's device list), `icon-2xl` 2.6 (round icon-only buttons), `icon-3xl` 3.4 (empty states), `icon-4xl` 3.8 (Create Pod's outcome). An `Icon` without a class is 1em. A slot that needs one step off the scale derives it from a token in CSS: Create Pod is `icon-create-pod`, 2.6 + .2rem, since its larger viewBox shrinks the Pod ring back to the others' size. The app logo is sized by where it sits (`--logo-titlebar`, `--logo-head`).
- **Round icon-only buttons** (`.btn.icon-only`, 3.8rem) draw their icon at `icon-2xl`. The Pod detail page's Reconnect is `icon-md`: its circle is only as high as the status pill beside it.
- **The app logo is not an icon.** A coral disc, a white 270° arc open at the bottom forming an "A", and a crossbar fading into an uneven two-peak charcoal sound wave. It keeps its own colours, so it is `Components/AppLogo.razor` painted from `--brand-*`. `assets/brand/auris-logo.svg` is its only source; the component repeats that geometry and the exe icon is generated from the file (`tools/icon-gen/gen_app_icon.py`). Titlebar (3.3rem, in a slot as wide as the nav rail so it centres over the rail's icons; a detail page's Back control takes the same slot), splash, Info page. No dark variant: the disc reads on both.
- **Links to another page** (Go to pairing, row arrows) use `chevron_circle_right`; the icon-only View card / View Pod buttons use the bare chevron (their own ring is the circle). A link leaving Nexus uses `open`.
- **An unpaired Pod** outside the Dashboard is `Unpaired`, Fluent's `link_off` — its slash matches the set's other "off" glyphs.

## 8.9 Content Width and Scrollbars

**Entering a page starts at its top.** The list pages share one scroll container (in `MainLayout`), so a container left scrolled carried its position into the next page; `Components/PageScroll` is every page's container and scrolls back to the top whenever the path changes — a new page, or a detail page's tab — but not on a change of query alone.

Every scrollable page's content is **capped at a max-width and centred**, uniformly. The **scroll container spans the full width** and the capped content sits inside it, so the scrollbar renders at the window edge (easy to get backwards by capping the scrolling element). Scrollbars are **custom-styled everywhere**: no arrow buttons, a transparent track, a thumb from `--border`/`--text-faint` (idle/hover).

**Every page keeps its header in view.** The title block (a list page's title and sub-line, Info's logo head, a detail page's whole header including tabs) is `.page-top`: sticky inside the page's scroll container. Its background spans the scroll container exactly (a size container, `100cqw`), and its lower edge is a fade — solid for its first stretch, starting 1rem below the last line of text — that comes in over the first 2.4rem of scrolling (a scroll-driven animation, no script) and is absent at rest.

## 8.10 Blazor Component and CSS Rules

Binding for every component, on top of [root §10](../../CLAUDE.md). Enforced by `MarkupRulesTests` (each check was proven to fail on a planted violation).

- **Three files per component**: `.razor` holds markup and simple bindings only; `.razor.cs` the partial class with all logic; `.razor.css` only what is component-specific (§8.1). **No `@code` block, no inline `style=`, no `<style>` block in a `.razor` file**, without exception: the docked trace panel's dragged size is a `--dock-size` property that `nexus.js` sets on the panel and `app.css` reads.
- **No size in markup**: no `width`/`height` attribute (an SVG's included), no size parameter on a component. An icon's size is its class (§8.8).
- **Small, single-purpose components.** Extract a child when a section is meaningfully more complex than its surroundings, easy to get subtly wrong, or reusable (buttons, cards, pills, rows, fields, dialogs) — not trivial one-off markup.
- **Strongly typed `[Parameter]` properties**; no loose `object`/dictionary parameters.
- **`rem` for every size** (fonts, spacing, radii, widths, heights, line heights, icon sizes, the optical `--lift`), **at most one decimal**; **`px` only for hairlines** (borders, dividers, focus rings, ≤2.5px). **The root is 10px** (`--root-size: 62.5%` on `html`), so a one-decimal rem is exactly a whole pixel and every size lands on the pixel grid; it is the one value that scales the whole UI, free to be tuned (user, 2026-10-07: the outcome matters, not the value). The sizes were converted 2026-10-07 from the earlier 19px root by rounding each one's on-screen size to the nearest pixel, checked screen by screen against captures of the app before. The docked trace panel's dragged size stays in CSS pixels (a size the user set, not a design value).
- **Themed values come from `tokens.css`** (§8.1); a component-stylesheet literal only when genuinely one-off and not themed — a colour literal never.
- **Icons are inline SVG** through the single `Icon` component, `currentColor` — never an icon font, never from the network.
- **`ErrorBoundary` around every region that can fail independently** — each routed page (from its layout), the trace panel, the Debug tab — as `Components/SafeRegion.razor`: the error with Try again, recovered on navigation too, rendering no element of its own. Otherwise one exception stops the renderer and leaves a window that looks alive but ignores every click.
- **DI lifetimes for a desktop app**: **singleton** for what is shared for the app's lifetime and owns something real (`NexusClient`, the state mirror, the window) — thread-safe where it holds mutable state reached from pipe threads; **scoped** for per-render-tree state recreated with the Blazor root (anything tied to `IJSRuntime` or a `DotNetObjectReference`, which a reload replaces); **transient** for cheap stateless helpers. **A singleton must never cache a JS-runtime-bound object** (the root cause of the old F5 renderer crash).
- **Centring is measured, not assumed.** A glyph centred in a circle needs both sizes in whole pixels with an even difference, since the glyph snaps to the pixel grid: every icon size is even (§8.8) and so is every circle. A circle that frames one glyph (status badge, Pod badge, notification icon) is the glyph plus padding, so its margin is equal by construction; a circle that must match its neighbours whatever their glyph (`.btn.icon-only`, the titlebar's `.icon-btn`, `.icon-link`, the nav rail's items) has a fixed even size, the rail's padding derived from it and the icon. Labelled controls set their line height in rem, so their height is whole and even (Reconnect takes its circle from the pill's height); each lifts its text by `--lift` (.1rem) and moves its element children back down so icons stay centred. Circles with a glyph sit on their own layer (`will-change: transform`), so circle and glyph snap together where layout puts them on a fractional position; an icon-only button never holds a circled glyph (two concentric rings expose any half-pixel); a radio's dot is painted in the ring's own box. Any change is re-checked over CDP (`getBoundingClientRect` of each glyph against its circle) and by screenshot, not by eye alone.
