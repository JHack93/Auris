// The only JavaScript in Auris Nexus, and deliberately the smallest possible amount of it: src/Auris.Nexus/CLAUDE.md
// §2 chose Blazor Hybrid precisely to avoid a JS translation layer, so nothing here does UI work. What is left is
// the three things a Blazor component genuinely cannot reach on its own — the OS theme preference, the pointer
// gymnastics of dragging a frameless window, and the scroll position of a live log.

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

window.aurisWindow = (() => {
    // §3.5's frameless window needs a drag region, and WebView2 does not honour -webkit-app-region the way an
    // Electron host would: the CSS class is only a marker, and the move has to be done by hand. We capture the
    // pointer so a fast drag that leaves the region keeps working, and report deltas — never absolute screen
    // coordinates, which the WebView cannot observe correctly on a multi-monitor or scaled desktop (§13).
    let host = null;
    let dragging = false;
    let originX = 0;
    let originY = 0;

    const onMove = e => {
        if (!dragging) return;
        const dx = Math.round(e.screenX - originX);
        const dy = Math.round(e.screenY - originY);
        if (dx === 0 && dy === 0) return;
        originX = e.screenX;
        originY = e.screenY;
        host.invokeMethodAsync('MoveWindowBy', dx, dy);
    };

    const onUp = e => {
        if (!dragging) return;
        dragging = false;
        try { e.target.releasePointerCapture?.(e.pointerId); } catch { /* the element may already be gone */ }
    };

    return {
        registerHost: dotNetRef => { host = dotNetRef; },

        // Blazor's PointerEventArgs already carries the screen coordinates and the pointer id, so the drag starts
        // from what the component received rather than from a second lookup of the live event — which by the time
        // an interop call lands is no longer the current one.
        beginDragById: (elementId, pointerId, screenX, screenY) => {
            if (!host) return;
            dragging = true;
            originX = screenX;
            originY = screenY;
            const element = document.getElementById(elementId);
            try { element?.setPointerCapture(pointerId); } catch { /* capture is an optimisation, not a requirement */ }
        },

        init: () => {
            window.addEventListener('pointermove', onMove);
            window.addEventListener('pointerup', onUp);
            window.addEventListener('pointercancel', onUp);
        },
    };
})();

window.aurisScroll = {
    // The trace terminal follows the tail only while the user is already at the bottom (§7.3): scrolling up to
    // read something must not be yanked back by the next frame that arrives.
    isAtBottom: element => !element || element.scrollHeight - element.scrollTop - element.clientHeight < 24,
    toBottom: element => { if (element) element.scrollTop = element.scrollHeight; },
};

window.aurisWindow.init();
