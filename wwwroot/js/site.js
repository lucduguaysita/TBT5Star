// Colour theme menu in the navigation bar. The theme itself is applied by the small script in the
// layout's <head> (window.tb5Theme), so pages never flash the wrong colours while loading.
(() => {
    'use strict';

    const LABELS = { auto: 'Automatic', light: 'Light', dark: 'Dark' };
    const menu = document.getElementById('theme-menu');
    if (!menu || !window.tb5Theme) { return; }

    function show() {
        const choice = window.tb5Theme.get();
        document.getElementById('theme-current-icon').setAttribute('href', `#theme-${choice}`);
        document.getElementById('theme-current-label').textContent = LABELS[choice] ?? LABELS.auto;
        menu.setAttribute('aria-label', `Colour theme: ${LABELS[choice] ?? LABELS.auto}`);
        document.querySelectorAll('[data-theme-value]').forEach(item => {
            const on = item.dataset.themeValue === choice;
            item.classList.toggle('active', on);
            item.setAttribute('aria-pressed', String(on));
        });
    }

    document.querySelectorAll('[data-theme-value]').forEach(item => item.addEventListener('click', () => {
        window.tb5Theme.set(item.dataset.themeValue);
        show();
    }));
    window.addEventListener('storage', show); // changed in another tab

    show();
})();

// Administrator menu in the navigation bar. It asks the app's window (MainForm) to restart elevated or to
// remember "Always start as administrator", over WebView2's message channel; in an ordinary browser there
// is no such channel, so the menu stays hidden.
(() => {
    'use strict';

    const item = document.getElementById('admin-menu-item');
    const host = window.chrome?.webview;
    if (!item || !host) { return; }
    item.hidden = false;

    const always = document.getElementById('admin-always');
    const error = document.getElementById('admin-error');
    const setAlways = on => always.setAttribute('aria-checked', String(on));

    const restart = () => host.postMessage({ type: 'restart-admin' });
    document.getElementById('admin-restart')?.addEventListener('click', restart);
    // Other "Restart as administrator" links on the pages (hidden in a browser, like the menu).
    document.querySelectorAll('[data-admin-restart]').forEach(button => {
        button.hidden = false;
        button.addEventListener('click', restart);
    });
    always.addEventListener('click', () => {
        const on = always.getAttribute('aria-checked') !== 'true';
        setAlways(on);
        host.postMessage({ type: 'always-admin', value: on });
    });

    // The window's answer: the setting as saved, and whether saving worked.
    host.addEventListener('message', e => {
        if (e.data?.type !== 'admin-state') { return; }
        setAlways(e.data.always);
        error.hidden = e.data.saved;
    });
})();

// Live notifications from the app (server-sent events): "devices" when the USB picture changed,
// "log" with each new device log entry. tb5Live.on(type, handler) opens the connection on first use.
window.tb5Live = (() => {
    'use strict';

    const handlers = {};
    let source = null;

    function attach(type) {
        source.addEventListener(type, e => {
            let data = e.data;
            try { data = JSON.parse(e.data); } catch { /* plain text */ }
            for (const h of handlers[type]) {
                try { h(data); } catch (err) { console.warn(`Handling a "${type}" notification failed`, err); }
            }
        });
    }

    return {
        on(type, handler) {
            if (!handlers[type]) {
                handlers[type] = [];
                if (source) { attach(type); }
            }
            handlers[type].push(handler);
            if (!source && window.EventSource) {
                source = new EventSource('/api/devices/events');   // reconnects by itself if dropped
                Object.keys(handlers).forEach(attach);
            }
        },
    };
})();

// Small notices in the bottom-right corner. A problem notice is red, stays longer, and links to the Events page.
window.tb5Toast = (() => {
    'use strict';

    let timer = 0;
    return (text, { problem = false, href = null, ms = 2500 } = {}) => {
        let el = document.getElementById('tb5-toast');
        if (!el) {
            el = document.createElement('a');
            el.id = 'tb5-toast';
            el.setAttribute('role', 'status');
            document.body.appendChild(el);
        }
        el.className = `tb5-toast${problem ? ' problem' : ''}`;
        el.textContent = text;
        if (href) { el.href = href; } else { el.removeAttribute('href'); }
        requestAnimationFrame(() => el.classList.add('show'));
        clearTimeout(timer);
        timer = setTimeout(() => el.classList.remove('show'), ms);
    };
})();

// Pages call tb5Devices.onChange(handler) to refresh themselves when a USB device arrives or leaves.
window.tb5Devices = (() => {
    'use strict';

    const handlers = [];

    async function changed() {
        for (const h of handlers) {
            try { await h(); } catch (e) { console.warn('Refreshing after a USB change failed', e); }
        }
        window.tb5Toast('USB devices changed · view updated');
    }

    return {
        onChange(handler) {
            if (handlers.length === 0) { window.tb5Live.on('devices', changed); }
            handlers.push(handler);
        },

        /// Re-reads the current page and swaps in its <main>, keeping the scroll position.
        async reloadMain() {
            const res = await fetch(location.pathname + location.search, { cache: 'no-store' });
            if (!res.ok) { return; }
            const doc = new DOMParser().parseFromString(await res.text(), 'text/html');
            const fresh = doc.querySelector('main');
            const main = document.querySelector('main');
            if (fresh && main) {
                const y = window.scrollY;
                main.replaceChildren(...fresh.childNodes);
                window.scrollTo(0, y);
            }
        },
    };
})();

// The device log (resets, I/O errors, devices that fail, connects and disconnects): every page gets a red notice
// for a new problem, and the Events menu item counts the problems not yet seen on the Events page.
window.tb5Log = (() => {
    'use strict';

    const SEEN_KEY = 'tb5star.eventsSeen';
    let entries = [];
    const listeners = [];
    const ready = fetch('/api/log', { cache: 'no-store' })
        .then(r => (r.ok ? r.json() : []))
        .catch(() => [])
        .then(list => { entries = list; updateBadge(); return entries; });

    const isProblem = e => e.severity !== 'info';
    const seen = () => { try { return Number(localStorage.getItem(SEEN_KEY)) || 0; } catch { return 0; } };

    function updateBadge() {
        const badge = document.getElementById('events-badge');
        if (!badge) { return; }
        const unseen = entries.filter(e => isProblem(e) && e.id > seen()).length;
        badge.textContent = unseen > 99 ? '99+' : String(unseen);
        badge.hidden = unseen === 0;
        badge.title = `${unseen} new problem${unseen === 1 ? '' : 's'} since you last opened Events`;
    }

    window.tb5Live.on('log', entry => {
        if (!entry || typeof entry !== 'object' || entries.some(e => e.id === entry.id)) { return; }
        entries.push(entry);
        for (const l of listeners) { l(entry); }
        if (isProblem(entry)) {
            window.tb5Toast(`⚠ ${entry.title}${entry.device ? ` · ${entry.device}` : ''}`, { problem: true, href: '/Events', ms: 9000 });
        }
        updateBadge();
    });

    return {
        /// All entries so far (oldest first), once loaded.
        all: () => ready.then(() => entries.slice()),
        /// Called with each new entry as it happens.
        onEntry(listener) { listeners.push(listener); },
        isProblem,
        markSeen() {
            const last = Math.max(0, ...entries.map(e => e.id));
            try { localStorage.setItem(SEEN_KEY, String(last)); } catch { /* ignore */ }
            updateBadge();
        },
    };
})();

// A drive's temperature for display: text, a colour class against the drive's own limits, and a description.
// Drives that don't state limits are judged against common SSD ones (70 °C warning, 80 °C critical).
window.tb5Heat = series => {
    const t = series?.temperatureCelsius;
    if (t == null) { return null; }
    const warning = series.warningCelsius ?? 70;
    const critical = series.criticalCelsius ?? 80;
    const level = t >= critical ? 'critical' : t >= warning ? 'warning' : 'ok';
    const limits = series.warningCelsius != null || series.criticalCelsius != null
        ? `warning at ${warning} °C, critical at ${critical} °C`
        : `drive states no limits; judged against ${warning} °C / ${critical} °C`;
    return {
        celsius: t,
        level,
        text: `${Math.round(t)} °C`,
        className: `tb5-heat-${level}`,
        title: `${Math.round(t)} °C (${limits})`,
    };
};

// A drive's thermal throttling (NVMe drives Windows talks to directly, e.g. in USB4 / Thunderbolt enclosures):
// null when the drive can't say; otherwise whether it is throttling now and a summary of its lifetime totals.
window.tb5Throttle = series => {
    const t = series?.throttle;
    if (!t) { return null; }
    const times = n => `${n.toLocaleString()} time${n === 1 ? '' : 's'}`;
    const duration = s => s >= 3600 ? `${(s / 3600).toFixed(1)} h` : s >= 60 ? `${Math.round(s / 60)} min` : `${s} s`;
    const total = t.lightCount + t.heavyCount;
    const history = total === 0
        ? 'never throttled'
        : `throttled ${times(total)} in its life (light: ${times(t.lightCount)}, ${duration(t.lightSeconds)}; `
          + `heavy: ${times(t.heavyCount)}, ${duration(t.heavySeconds)})`;
    return {
        now: t.now,
        text: t.now ? 'Throttling' : null,
        summary: `${t.now ? 'Throttling now. ' : 'Not throttling. '}${history[0].toUpperCase()}${history.slice(1)}.`,
    };
};
