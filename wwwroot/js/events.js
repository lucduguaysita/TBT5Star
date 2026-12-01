// Events page: the device log, newest first, updated live.
(() => {
    'use strict';

    const rows = document.getElementById('ev-rows');
    const empty = document.getElementById('ev-empty');
    const summary = document.getElementById('ev-summary');
    const showInfo = document.getElementById('ev-show-info');
    const onlyUsb = document.getElementById('ev-only-usb');
    const log = window.tb5Log;
    if (!rows || !log) { return; }

    const SEVERITY = {
        error: { label: 'Error', badge: 'text-bg-danger' },
        warning: { label: 'Warning', badge: 'text-bg-warning' },
        info: { label: 'Info', badge: 'bg-body-tertiary text-body border' },
    };
    let entries = [];

    function el(tag, className, text) {
        const e = document.createElement(tag);
        if (className) { e.className = className; }
        if (text != null) { e.textContent = text; }
        return e;
    }

    function when(iso) {
        const d = new Date(iso);
        const today = new Date().toDateString() === d.toDateString();
        return today
            ? d.toLocaleTimeString()
            : `${d.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' })} ${d.toLocaleTimeString()}`;
    }

    function row(e, fresh) {
        const sev = SEVERITY[e.severity] ?? SEVERITY.info;
        const tr = el('tr', `ev-row-${e.severity}${fresh ? ' ev-new' : ''}`);

        const time = el('td', 'ev-time', when(e.time));
        time.title = new Date(e.time).toString();

        const what = el('td');
        what.append(el('span', `badge ${sev.badge} me-2`, sev.label), el('span', 'fw-semibold', e.title));

        const device = el('td');
        if (e.device) {
            device.append(el('div', null, e.device));
            if (e.path) { device.append(el('div', 'ev-detail', `via ${e.path}`)); }
        } else {
            device.append(el('span', 'text-body-secondary fst-italic', 'not matched'));
            device.title = 'The event names a disk or adapter that is not one of the USB / USB4 devices shown now (an internal drive, or one unplugged since).';
        }

        const details = el('td');
        details.append(el('div', null, e.detail), el('div', 'ev-detail', e.source));

        tr.append(time, what, device, details);
        return tr;
    }

    const visible = e => (showInfo.checked || log.isProblem(e)) && (!onlyUsb.checked || e.device);

    function render() {
        const list = entries.filter(visible).slice().reverse();
        rows.replaceChildren(...list.map(e => row(e, false)));
        empty.hidden = list.length > 0;
        const problems = entries.filter(log.isProblem).length;
        summary.textContent = `${problems} problem${problems === 1 ? '' : 's'} · ${entries.length} event${entries.length === 1 ? '' : 's'} in all`;
    }

    showInfo.addEventListener('change', render);
    onlyUsb.addEventListener('change', render);

    log.all().then(list => {
        entries = list;
        render();
        log.markSeen();
    });

    log.onEntry(e => {
        entries.push(e);
        if (visible(e)) {
            rows.prepend(row(e, true));
            empty.hidden = true;
        }
        const problems = entries.filter(log.isProblem).length;
        summary.textContent = `${problems} problem${problems === 1 ? '' : 's'} · ${entries.length} event${entries.length === 1 ? '' : 's'} in all`;
        log.markSeen();
    });
})();
