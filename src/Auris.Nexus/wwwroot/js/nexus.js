// The only JavaScript in Auris Nexus, and deliberately the smallest possible amount of it: src/Auris.Nexus/CLAUDE.md
// §2 chose Blazor Hybrid precisely to avoid a JS translation layer, so nothing here does UI work. What is left is
// the few things a Blazor component genuinely cannot reach on its own — the OS theme preference, the scroll
// position of a live log, and whether the pointer is still over the page. (Window dragging used to live here too; the WPF host does it natively, §3.5.)

window.aurisTheme = (() => {
    const query = window.matchMedia('(prefers-color-scheme: dark)');
    let subscriber = null;

    // §8.2/§4.1: subscribed, never polled. The listener stays attached for the app's lifetime because "Match OS"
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

        apply: theme => {
            document.documentElement.setAttribute('data-theme', theme);
        },
    };
})();

// The page's language is the UI language (§9), set by each window's LanguageScope — at first render and on a change.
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

window.aurisScroll = {
    // The trace terminal follows the tail only while the user is already at the bottom (§7.3): scrolling up to
    // read something must not be yanked back by the next frame that arrives.
    isAtBottom: element => !element || element.scrollHeight - element.scrollTop - element.clientHeight < 24,
    toBottom: element => { if (element) element.scrollTop = element.scrollHeight; },
};

window.aurisDock = {
    // The docked trace terminal's resize handle (§7.3). The drag itself is here, applied straight to the panel's
    // style so it follows the pointer frame by frame; .NET hears only the final size, once, on release — to render and
    // remember it. A double-click puts the default size back. Attached once per handle element.
    attach: (handle, panel, axis, dotNetRef, min, defaultSize) => {
        handle.aurisDockRef = dotNetRef;
        if (handle.aurisDockAttached) return;
        handle.aurisDockAttached = true;

        const prop = axis === 'vertical' ? 'width' : 'height';
        let start = null;

        handle.addEventListener('pointerdown', e => {
            if (e.button !== 0) return;
            const rect = panel.getBoundingClientRect();
            start = { pos: axis === 'vertical' ? e.clientX : e.clientY, size: axis === 'vertical' ? rect.width : rect.height };
            handle.setPointerCapture(e.pointerId);
            e.preventDefault();
        });

        handle.addEventListener('pointermove', e => {
            if (!start) return;
            const parent = panel.parentElement.getBoundingClientRect();
            const max = (axis === 'vertical' ? parent.width : parent.height) * 0.75;
            const delta = start.pos - (axis === 'vertical' ? e.clientX : e.clientY);
            panel.style[prop] = Math.round(Math.min(max, Math.max(min, start.size + delta))) + 'px';
        });

        const end = e => {
            if (!start) return;
            start = null;
            handle.releasePointerCapture(e.pointerId);
            handle.aurisDockRef.invokeMethodAsync('OnResized', Math.round(panel.getBoundingClientRect()[prop]));
        };
        handle.addEventListener('pointerup', end);
        handle.addEventListener('pointercancel', end);
        handle.addEventListener('dblclick', () => handle.aurisDockRef.invokeMethodAsync('OnResized', defaultSize));
    },
};
