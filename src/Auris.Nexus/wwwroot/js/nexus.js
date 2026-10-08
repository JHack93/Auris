// The only JavaScript in Auris Nexus, and deliberately the smallest possible amount of it: docs/nexus/02-stack.md
// §2 chose Blazor Hybrid precisely to avoid a JS translation layer, so nothing here does UI work. What is left is
// the few things a Blazor component genuinely cannot reach on its own — the OS theme preference, the scroll
// position of a live log, whether the pointer is still over the page, and a tab strip's chevrons and drag-scrolling. (Window dragging used to live here too; the WPF host does it natively, docs/nexus/03-lifecycle.md §3.5.)

window.aurisTheme = (() => {
    const query = window.matchMedia('(prefers-color-scheme: dark)');
    let subscriber = null;

    // docs/nexus/08-theming.md §8.2, root CLAUDE.md §4.1: subscribed, never polled. The listener stays attached for the app's lifetime because "Match OS"
    // can be re-selected at any time; ThemeService simply stops acting on it while an explicit override is set.
    query.addEventListener('change', e => {
        if (subscriber) {
            subscriber.invokeMethodAsync('OnOsThemeChanged', e.matches ? 'dark' : 'light');
        }
    });

    return {
        current: () => (query.matches ? 'dark' : 'light'),

        subscribe: dotNetRef => {
            subscriber = dotNetRef;
            return query.matches ? 'dark' : 'light';
        },

        // The UI size travels with the theme: both are how the page is drawn, set by ThemeService on every page.
        apply: (theme, scale) => {
            document.documentElement.setAttribute('data-theme', theme);
            document.documentElement.style.setProperty('--ui-scale', scale);
        },
    };
})();

// The page's language is the UI language (docs/nexus/09-localization.md §9), set by each window's LanguageScope — at first render and on a change.
window.aurisLanguage = {
    apply: lang => { document.documentElement.lang = lang; },
};

// Number fields change only by typing (backlog D6). A wheel over the focused field would step its value; letting go of
// focus first leaves the value alone and lets the page scroll as the user meant. The arrow keys step it too.
document.addEventListener('wheel', e => {
    if (e.target instanceof HTMLInputElement && e.target.type === 'number' && e.target === document.activeElement) {
        e.target.blur();
    }
}, { capture: true, passive: true });

document.addEventListener('keydown', e => {
    if ((e.key === 'ArrowUp' || e.key === 'ArrowDown') && e.target instanceof HTMLInputElement && e.target.type === 'number') {
        e.preventDefault();
    }
}, true);

// The nav rail's expansion must end when the pointer leaves the window from it, which Chromium does not reliably notice
// (not across the resize border, not on a fast move). While the rail is open the host watches the cursor (Hosting/
// PointerAwayWatcher.cs) and, once it is outside, calls away(): the page is marked `pointer-away`, which switches the
// rail's hover off, until the pointer moves over the page again.
window.aurisPointer = (() => {
    const root = document.documentElement;
    const post = message => window.chrome?.webview?.postMessage(message);
    let railOpen = false;

    const track = e => {
        const onRail = e.target instanceof Element && e.target.closest('.nav-rail') !== null;
        if (onRail !== railOpen) {
            railOpen = onRail;
            post(onRail ? 'rail-open' : 'rail-closed');
        }
    };

    document.addEventListener('pointerover', track, { passive: true });

    // Coming back, Chromium may still believe the pointer never left its element and send no pointerover; the first
    // move re-evaluates instead. Only then, so an ordinary move costs one class check.
    document.addEventListener('pointermove', e => {
        if (root.classList.contains('pointer-away')) {
            root.classList.remove('pointer-away');
            track(e);
        }
    }, { passive: true });

    return {
        away: () => {
            root.classList.add('pointer-away');
            railOpen = false;
        },
    };
})();

// A detail page's tab strip scrolls sideways when the tabs do not fit, and a mouse cannot drag-scroll by itself the
// way a finger can. One listener for every strip, present or future: a press that moves past a few pixels becomes a
// drag and does not also select the tab it started on; a press that stays put is an ordinary click.
(() => {
    const threshold = 4;
    let drag = null;

    document.addEventListener('pointerdown', e => {
        const strip = e.button === 0 && e.target instanceof Element ? e.target.closest('.tabs') : null;
        if (strip && strip.scrollWidth > strip.clientWidth) {
            drag = { strip, id: e.pointerId, x: e.clientX, left: strip.scrollLeft, moved: false };
        }
    });

    document.addEventListener('pointermove', e => {
        if (!drag || e.pointerId !== drag.id) return;
        const dx = e.clientX - drag.x;
        if (!drag.moved && Math.abs(dx) < threshold) return;
        if (!drag.moved) {
            drag.moved = true;
            drag.strip.setPointerCapture(e.pointerId);
            drag.strip.classList.add('dragging');
        }
        drag.strip.scrollLeft = drag.left - dx;
    }, { passive: true });

    const end = e => {
        if (!drag || e.pointerId !== drag.id) return;
        const { strip, moved } = drag;
        drag = null;
        if (!moved) return;
        strip.classList.remove('dragging');
        // The click that ends a drag is not a tab selection. It arrives in the same task as the pointerup, if at all,
        // so the blocker is dropped on the next one either way and can never swallow a later, real click.
        const block = ev => { ev.stopPropagation(); ev.preventDefault(); };
        document.addEventListener('click', block, { capture: true, once: true });
        setTimeout(() => document.removeEventListener('click', block, { capture: true }), 0);
    };
    document.addEventListener('pointerup', end);
    document.addEventListener('pointercancel', end);
})();

// Which chevrons a tab strip shows (Components/TabStrip): each only while there is more to scroll to on its side.
// Kept current by the strip's own scroll events and by resize observation of the row and its tabs — never polled.
// A chevron click scrolls by the room between the chevrons; the row's snapping then settles on a whole tab.
window.aurisTabs = {
    attach: strip => {
        if (!strip || strip.aurisTabsAttached) return;
        strip.aurisTabsAttached = true;

        const tabs = strip.querySelector('.tabs');
        const update = () => {
            const max = tabs.scrollWidth - tabs.clientWidth;
            strip.classList.toggle('can-prev', tabs.scrollLeft > 1);
            strip.classList.toggle('can-next', tabs.scrollLeft < max - 1);
        };

        // Labels change width with the language, and a tab can be added or dropped by a re-render: watch each tab too.
        const resized = new ResizeObserver(update);
        const watchTabs = () => { for (const tab of tabs.children) resized.observe(tab); update(); };
        resized.observe(tabs);
        new MutationObserver(watchTabs).observe(tabs, { childList: true });
        tabs.addEventListener('scroll', update, { passive: true });

        // The clicked chevron's own width, measured at each click: the UI size setting changes it live.
        const page = e => { const chevron = e.currentTarget.offsetWidth; return Math.max(tabs.clientWidth - 2 * chevron, chevron); };
        strip.querySelector('.tab-scroll.prev').addEventListener('click', e => tabs.scrollBy({ left: -page(e) }));
        strip.querySelector('.tab-scroll.next').addEventListener('click', e => tabs.scrollBy({ left: page(e) }));

        watchTabs();
    },
};

window.aurisScroll = {
    // The trace terminal follows the tail only while the user is already at the bottom (docs/nexus/07-release-variants.md §7.3): scrolling up to
    // read something must not be yanked back by the next frame that arrives.
    isAtBottom: element => !element || element.scrollHeight - element.scrollTop - element.clientHeight < 24,
    toBottom: element => { if (element) element.scrollTop = element.scrollHeight; },
    // Instant, not smooth: a page entered is shown from its top, not scrolled up to it (Components/PageScroll).
    toTop: element => { if (element) element.scrollTo({ top: 0, behavior: 'instant' }); },
};

window.aurisDock = {
    // The docked trace terminal's resize handle (docs/nexus/07-release-variants.md §7.3). The panel's size is the user's, in CSS pixels:
    // it lives here as the panel's --dock-size property (read by app.css), never in markup. The drag updates it frame by
    // frame; .NET hears only the final size, once, on release, to remember it, and hands the remembered size back on
    // every render. A double-click puts the default size back. Listeners are attached once per handle element.
    attach: (handle, panel, axis, dotNetRef, min, defaultSize, size) => {
        handle.aurisDockRef = dotNetRef;
        const prop = axis === 'vertical' ? 'width' : 'height';
        const apply = px => panel.style.setProperty('--dock-size', px + 'px');
        // A render during a drag (log lines land constantly) must not snap the panel back to the size remembered before it.
        if (!handle.aurisDockStart) apply(size);
        if (handle.aurisDockAttached) return;
        handle.aurisDockAttached = true;

        handle.addEventListener('pointerdown', e => {
            if (e.button !== 0) return;
            const rect = panel.getBoundingClientRect();
            handle.aurisDockStart = { pos: axis === 'vertical' ? e.clientX : e.clientY, size: rect[prop] };
            handle.setPointerCapture(e.pointerId);
            e.preventDefault();
        });

        handle.addEventListener('pointermove', e => {
            const start = handle.aurisDockStart;
            if (!start) return;
            const parent = panel.parentElement.getBoundingClientRect();
            const max = parent[prop] * 0.75;
            const delta = start.pos - (axis === 'vertical' ? e.clientX : e.clientY);
            apply(Math.round(Math.min(max, Math.max(min, start.size + delta))));
        });

        const end = e => {
            if (!handle.aurisDockStart) return;
            handle.aurisDockStart = null;
            handle.releasePointerCapture(e.pointerId);
            handle.aurisDockRef.invokeMethodAsync('OnResized', Math.round(panel.getBoundingClientRect()[prop]));
        };
        handle.addEventListener('pointerup', end);
        handle.addEventListener('pointercancel', end);
        handle.addEventListener('dblclick', () => {
            apply(defaultSize);
            handle.aurisDockRef.invokeMethodAsync('OnResized', defaultSize);
        });
    },
};
