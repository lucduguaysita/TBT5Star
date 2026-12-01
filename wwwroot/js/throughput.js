// Live throughput: polls /api/throughput every second and draws, per device and per
// dock / hub / controller, a two-series line chart (to the PC / to the device) with live stats.
(() => {
    'use strict';

    const SVG_NS = 'http://www.w3.org/2000/svg';
    const POLL_MS = 1000;
    const CHART_HEIGHT = 180;
    const MARGIN = { left: 66, right: 84, top: 12, bottom: 24 };

    // What "in" and "out" mean for each kind of series.
    const DIRECTION_LABELS = {
        disk: ['Read', 'Write'],
        network: ['Received', 'Sent'],
        mixed: ['To PC', 'To device'],
        group: ['To PC', 'To device'],
    };
    const OPS_LABEL = { disk: 'I/O per second', network: 'Packets per second', mixed: 'Operations per second' };

    const $ = id => document.getElementById(id);
    const state = { windowMs: 300000, data: null, hover: new Map(), failures: 0 };
    const cards = new Map();

    // ---------- formatting ----------

    function scaled(value, units) {
        let i = 0;
        while (Math.abs(value) >= 1000 && i < units.length - 1) { value /= 1000; i++; }
        const digits = i === 0 ? 0 : value >= 100 ? 0 : value >= 10 ? 1 : 2;
        return `${value.toFixed(digits)} ${units[i]}`;
    }
    const fmtRate = v => (v == null || Number.isNaN(v) ? '-' : scaled(v, ['B/s', 'KB/s', 'MB/s', 'GB/s', 'TB/s']));
    const fmtBytes = v => (v == null ? '-' : scaled(v, ['B', 'KB', 'MB', 'GB', 'TB']));
    // IOPS, compact for the axis: 850, 2.5k, 12.5k, 1.2M (one decimal at most, none when it's .0).
    const fmtOps = v => v == null || Number.isNaN(v) ? '-'
        : v >= 1e6 ? `${+(v / 1e6).toFixed(1)}M`
        : v >= 1e3 ? `${+(v / 1e3).toFixed(1)}k`
        : `${Math.round(v)}`;
    // A chart gets the IOPS axis when the series has disk operations (not for network adapters).
    const hasOps = s => Array.isArray(s.ops) && s.ops.some(v => v != null);
    const fmtTime = ms => new Date(ms).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });

    function niceMax(max) {
        if (max <= 0) { return 1000; }
        const exp = Math.pow(10, Math.floor(Math.log10(max)));
        for (const step of [1, 2, 2.5, 5, 10]) {
            if (step * exp >= max) { return step * exp; }
        }
        return 10 * exp;
    }

    // ---------- stats over the visible window ----------

    function windowRange(times) {
        const end = times.length ? times[times.length - 1] : Date.now();
        const start = end - state.windowMs;
        let first = times.findIndex(t => t >= start);
        if (first < 0) { first = times.length; }
        return { start, end, first };
    }

    function stats(values, first) {
        let sum = 0, n = 0, peak = null, now = null;
        for (let i = first; i < values.length; i++) {
            const v = values[i];
            if (v == null) { continue; }
            sum += v; n++;
            peak = peak == null ? v : Math.max(peak, v);
        }
        for (let i = values.length - 1; i >= first; i--) {
            if (values[i] != null) { now = values[i]; break; }
        }
        return { now, avg: n ? sum / n : null, peak };
    }

    // ---------- DOM helpers ----------

    function el(tag, className, text) {
        const e = document.createElement(tag);
        if (className) { e.className = className; }
        if (text != null) { e.textContent = text; }
        return e;
    }

    function svgEl(name, attrs, parent) {
        const e = document.createElementNS(SVG_NS, name);
        for (const [k, v] of Object.entries(attrs || {})) { e.setAttribute(k, v); }
        if (parent) { parent.appendChild(e); }
        return e;
    }

    function icon(id) {
        const svg = svgEl('svg', { class: 'usb-icon', 'aria-hidden': 'true' });
        svgEl('use', { href: `#${id}` }, svg);
        return svg;
    }

    // ---------- cards ----------

    function createCard(series) {
        const card = el('div', 'card tp-card mb-3');
        const header = el('div', 'card-header d-flex flex-wrap align-items-center gap-2');
        const iconHolder = el('span', 'd-inline-flex');
        const label = el('span', 'fw-semibold');
        const path = el('span', 'small text-body-secondary');
        const throttle = el('span', 'badge tb5-throttle ms-auto', 'Throttling');
        throttle.hidden = true;
        const temp = el('span', 'badge tp-temp');
        temp.hidden = true;
        const badge = el('span', 'badge');
        header.append(iconHolder, label, path, throttle, temp, badge);

        const body = el('div', 'card-body');
        const row = el('div', 'row g-3');
        const chartCol = el('div', 'col-lg-8');
        const legend = el('div', 'tp-legend');
        const chart = el('div', 'tp-chart');
        const tooltip = el('div', 'tp-tooltip');
        tooltip.hidden = true;
        chart.append(tooltip);
        chartCol.append(legend, chart);

        const statsCol = el('div', 'col-lg-4');
        const table = el('table', 'table table-sm tp-stats mb-0');
        statsCol.append(table);
        row.append(chartCol, statsCol);
        body.append(row);
        card.append(header, body);

        const c = { card, iconHolder, label, path, throttle, temp, badge, legend, chart, tooltip, table, iconId: null, kind: null };
        wireHover(c, series.id);
        return c;
    }

    function updateCard(c, s, times) {
        if (c.iconId !== s.icon) {
            c.iconHolder.replaceChildren(icon(s.icon));
            c.iconId = s.icon;
        }
        c.label.textContent = s.label;
        c.path.textContent = [
            s.path ? `via ${s.path}` : '',
            s.covers?.length ? `includes ${s.covers.join(' › ')}` : '',
        ].filter(Boolean).join(' · ');
        c.card.classList.toggle('tp-absent', !s.present);
        // Badges on the right, first one pushed there: throttling, temperature, kind.
        const throttling = window.tb5Throttle?.(s);
        c.throttle.hidden = !throttling?.now;
        c.throttle.title = throttling?.summary ?? '';
        const heat = window.tb5Heat?.(s);
        c.temp.hidden = !heat;
        if (heat) {
            c.temp.textContent = heat.text;
            c.temp.className = `badge tp-temp ${c.throttle.hidden ? 'ms-auto ' : ''}${heat.className}`;
            c.temp.title = heat.title;
        }
        c.badge.className = `badge ${c.temp.hidden && c.throttle.hidden ? 'ms-auto ' : ''}${s.present ? 'bg-body-tertiary text-body border' : 'text-bg-secondary'}`;
        c.badge.textContent = !s.present ? 'unplugged'
            : s.kind === 'group' ? `${s.deviceCount} measured device${s.deviceCount === 1 ? '' : 's'}`
            : s.kind === 'disk' ? 'storage' : s.kind === 'network' ? 'network' : 'storage + network';

        const [inLabel, outLabel] = DIRECTION_LABELS[s.kind] || DIRECTION_LABELS.mixed;
        const legendKey = `${s.kind}|${s.linkBytesPerSecond ? 1 : 0}|${hasOps(s) ? 1 : 0}`;
        if (c.legendKey !== legendKey) {
            const directional = s.kind === 'disk' || s.kind === 'network';
            const items = [
                legendItem('in', directional ? `${inLabel} (to PC)` : inLabel),
                legendItem('out', directional ? `${outLabel} (to device)` : outLabel),
            ];
            if (s.linkBytesPerSecond) { items.push(legendItem('max', 'Link maximum')); }
            if (hasOps(s)) { items.push(legendItem('ops', 'IOPS (right scale)')); }
            c.legend.replaceChildren(...items);
            c.legendKey = legendKey;
        }

        const range = windowRange(times);
        drawChart(c, s, times, range);
        fillStats(c, s, range, inLabel, outLabel);
    }

    function legendItem(dir, text) {
        const item = el('span', 'tp-legend-item');
        item.append(el('i', `tp-key tp-key-${dir}`), document.createTextNode(text));
        return item;
    }

    function fillStats(c, s, range, inLabel, outLabel) {
        const sin = stats(s.in, range.first);
        const sout = stats(s.out, range.first);
        const rows = [
            ['Now', fmtRate(sin.now), fmtRate(sout.now)],
            ['Average', fmtRate(sin.avg), fmtRate(sout.avg)],
            ['Peak', fmtRate(sin.peak), fmtRate(sout.peak)],
            ['Total moved', fmtBytes(s.totalIn), fmtBytes(s.totalOut)],
        ];

        // Built off-page and swapped in whole, so the card never shrinks while it refreshes.
        const table = el('table', c.table.className);
        const thead = table.createTHead().insertRow();
        [['', ''], [inLabel, 'in'], [outLabel, 'out']].forEach(([text, dir]) => {
            const th = el('th', 'text-end');
            if (dir) { th.append(el('i', `tp-key tp-key-${dir}`), document.createTextNode(text)); }
            thead.append(th);
        });
        const tbody = table.createTBody();
        for (const [name, a, b] of rows) {
            const tr = tbody.insertRow();
            tr.append(el('th', 'fw-normal text-body-secondary', name), el('td', 'text-end', a), el('td', 'text-end', b));
        }

        // One extra line that puts the numbers in context.
        if (s.linkBytesPerSecond && sin.now != null) {
            const use = Math.max(sin.now, sout.now ?? 0) / s.linkBytesPerSecond;
            addWideRow(tbody, 'Link use', `${(use * 100).toFixed(use < 0.1 ? 1 : 0)}% of ${fmtRate(s.linkBytesPerSecond)}`);
        }
        const heat = window.tb5Heat?.(s);
        if (heat) {
            addWideRow(tbody, 'Temperature', heat.title);
        }
        const throttling = window.tb5Throttle?.(s);
        if (throttling) {
            addWideRow(tbody, 'Thermal throttling', throttling.summary);
        }
        if (s.linkLabel) {
            addWideRow(tbody, 'Link', s.linkLabel);
        }
        if (s.operations != null && OPS_LABEL[s.kind]) {
            addWideRow(tbody, OPS_LABEL[s.kind], Math.round(s.operations).toLocaleString());
        }

        c.table.replaceWith(table);
        c.table = table;
    }

    function addWideRow(tbody, name, value) {
        const tr = tbody.insertRow();
        const td = el('td', 'text-end', value);
        td.colSpan = 2;
        tr.append(el('th', 'fw-normal text-body-secondary', name), td);
    }

    // ---------- device log: problems to mark on the charts ----------

    let problems = [];
    addEventListener('DOMContentLoaded', () => {   // site.js (tb5Log) loads after this script
        const log = window.tb5Log;
        if (!log) { return; }
        const keep = e => log.isProblem(e) && e.pathIds?.length;
        log.all().then(list => { problems = list.filter(keep).map(e => ({ ...e, at: Date.parse(e.time) })); });
        log.onEntry(e => { if (keep(e)) { problems.push({ ...e, at: Date.parse(e.time) }); } });
    });

    function problemsFor(s, range) {
        return problems.filter(e => e.at >= range.start && e.at <= range.end && e.pathIds.includes(s.id));
    }

    // ---------- chart ----------

    function drawChart(c, s, times, range) {
        const width = Math.max(320, c.chart.clientWidth || 600);
        const height = CHART_HEIGHT;
        // With IOPS, its axis takes the right edge and the end labels sit between it and the plot.
        const ops = hasOps(s);
        const right = ops ? MARGIN.right + 44 : MARGIN.right;
        const plotW = width - MARGIN.left - right;
        const plotH = height - MARGIN.top - MARGIN.bottom;

        // The link's theoretical maximum is always in view, so the line shows how close the device gets to it.
        const link = s.linkBytesPerSecond || null;
        let max = link ?? 0;
        for (let i = range.first; i < times.length; i++) {
            max = Math.max(max, s.in[i] ?? 0, s.out[i] ?? 0);
        }
        const yMax = niceMax(max);
        const x = t => MARGIN.left + ((t - range.start) / state.windowMs) * plotW;
        const y = v => MARGIN.top + (1 - v / yMax) * plotH;

        // Secondary axis: IOPS on its own scale, sharing the gridlines.
        let opsMax = 0;
        if (ops) {
            for (let i = range.first; i < times.length; i++) { opsMax = Math.max(opsMax, s.ops[i] ?? 0); }
        }
        const y2Max = niceMax(opsMax || 1);
        const y2 = v => MARGIN.top + (1 - v / y2Max) * plotH;

        const svg = svgEl('svg', {
            width, height, viewBox: `0 0 ${width} ${height}`, class: 'tp-svg',
            role: 'img', 'aria-label': `${s.label}: throughput over time`,
        });

        // Recessive grid: solid hairlines, labels in the secondary ink.
        for (let k = 0; k <= 4; k++) {
            const v = (yMax / 4) * k;
            svgEl('line', { x1: MARGIN.left, x2: width - right, y1: y(v), y2: y(v), class: k === 0 ? 'tp-axis' : 'tp-grid' }, svg);
            svgEl('text', { x: MARGIN.left - 8, y: y(v) + 4, class: 'tp-tick', 'text-anchor': 'end' }, svg).textContent = fmtRate(v);
            if (ops) {
                svgEl('text', { x: width - 4, y: y2((y2Max / 4) * k) + 4, class: 'tp-tick tp-tick-ops', 'text-anchor': 'end' }, svg).textContent =
                    fmtOps((y2Max / 4) * k);
            }
        }
        if (ops) {
            // The axis title sits under the scale, on the time labels' row, where nothing else is.
            svgEl('text', { x: width - 4, y: height - 6, class: 'tp-tick tp-tick-ops tp-axis-title', 'text-anchor': 'end' }, svg).textContent = 'IOPS';
        }
        // Problems from the device log (resets, I/O errors...) on this device or behind this dock / hub: a red
        // marker at the moment it happened, with what happened in its tooltip.
        for (const e of problemsFor(s, range)) {
            const px = x(e.at);
            const g = svgEl('g', { class: `tp-event tp-event-${e.severity}` }, svg);
            svgEl('line', { x1: px, x2: px, y1: MARGIN.top, y2: height - MARGIN.bottom, class: 'tp-event-line' }, g);
            svgEl('path', { d: `M${px - 5},${MARGIN.top - 1}h10l-5,7z`, class: 'tp-event-mark' }, g);
            svgEl('title', {}, g).textContent =
                `${new Date(e.at).toLocaleTimeString()} · ${e.title}${e.device && e.deviceId !== s.id ? ` (${e.device})` : ''}
${e.detail}`;
        }

        // Theoretical maximum: a flat dashed reference line, labelled with what the link is.
        if (link) {
            svgEl('line', { x1: MARGIN.left, x2: width - right, y1: y(link), y2: y(link), class: 'tp-max-line' }, svg);
            const labelY = y(link) - 5 < MARGIN.top + 9 ? y(link) + 14 : y(link) - 5; // under the line when it is at the top
            svgEl('text', { x: MARGIN.left + 6, y: labelY, class: 'tp-max-label' }, svg).textContent =
                `Max ${fmtRate(link)}${s.linkLabel ? ` · ${s.linkLabel}` : ''}`;
        }

        const step = state.windowMs <= 60000 ? 15000 : 60000;
        for (let t = range.end, k = 0; t >= range.start - 1; t -= step, k++) {
            const label = k === 0 ? 'now' : step < 60000 ? `−${(k * step) / 1000}s` : `−${(k * step) / 60000}m`;
            svgEl('text', { x: x(t), y: height - 6, class: 'tp-tick', 'text-anchor': k === 0 ? 'end' : 'middle' }, svg).textContent = label;
        }

        const ends = [];
        for (const dir of ['in', 'out']) {
            const values = s[dir];
            let line = '', area = '', open = false, segStart = 0, lastX = 0;
            for (let i = range.first; i < times.length; i++) {
                const v = values[i];
                if (v == null) {
                    if (open) { area += `L${lastX},${y(0)}L${segStart},${y(0)}Z`; open = false; }
                    continue;
                }
                const px = x(times[i]), py = y(v);
                if (!open) { line += `M${px},${py}`; area += `M${px},${py}`; segStart = px; open = true; }
                else { line += `L${px},${py}`; area += `L${px},${py}`; }
                lastX = px;
            }
            if (open) { area += `L${lastX},${y(0)}L${segStart},${y(0)}Z`; }
            svgEl('path', { d: area, class: `tp-area tp-${dir}` }, svg);
            svgEl('path', { d: line, class: `tp-line tp-${dir}` }, svg);

            const last = values.length - 1;
            if (last >= range.first && values[last] != null) {
                ends.push({ dir, x: x(times[last]), y: y(values[last]), v: values[last] });
            }
        }

        // IOPS: a thinner dashed line on the right-hand scale, under the byte rates' end dots and labels.
        if (ops) {
            let line = '', open = false;
            for (let i = range.first; i < times.length; i++) {
                const v = s.ops[i];
                if (v == null) { open = false; continue; }
                line += `${open ? 'L' : 'M'}${x(times[i])},${y2(v)}`;
                open = true;
            }
            svgEl('path', { d: line, class: 'tp-line tp-ops' }, svg);
            const last = s.ops.length - 1;
            if (last >= range.first && s.ops[last] != null) {
                svgEl('circle', { cx: x(times[last]), cy: y2(s.ops[last]), r: 3, class: 'tp-dot tp-ops' }, svg);
            }
        }

        // End dots, and direct end labels only when they don't collide (the legend and table carry them otherwise).
        const labelled = ends.length === 2 ? Math.abs(ends[0].y - ends[1].y) >= 14 : true;
        for (const e of ends) {
            svgEl('circle', { cx: e.x, cy: e.y, r: 4, class: `tp-dot tp-${e.dir}` }, svg);
            if (labelled) {
                svgEl('text', { x: e.x + 9, y: e.y + 4, class: 'tp-end-label' }, svg).textContent = fmtRate(e.v);
            }
        }

        // Hover layer: crosshair + one tooltip with both series.
        const cross = svgEl('g', { class: 'tp-cross', visibility: 'hidden' }, svg);
        svgEl('line', { y1: MARGIN.top, y2: MARGIN.top + plotH, class: 'tp-cross-line' }, cross);
        svgEl('circle', { r: 4, class: 'tp-dot tp-in' }, cross);
        svgEl('circle', { r: 4, class: 'tp-dot tp-out' }, cross);
        svgEl('circle', { r: 3, class: 'tp-dot tp-ops', visibility: 'hidden' }, cross);
        svgEl('rect', { x: MARGIN.left, y: MARGIN.top, width: plotW, height: plotH, class: 'tp-hit' }, svg);

        // Swap in one step: never leave the chart empty, or the page height dips and the browser
        // scrolls the reader back up.
        const old = c.chart.querySelector('svg');
        if (old) { old.replaceWith(svg); } else { c.chart.prepend(svg); }
        c.geom = { x, y, y2: ops ? y2 : null, plotW, range, times, series: s, width };
        applyHover(c);
    }

    function wireHover(c, id) {
        const move = ev => {
            const rect = c.chart.getBoundingClientRect();
            state.hover.set(id, { px: ev.clientX - rect.left });
            applyHover(c, id);
        };
        c.chart.addEventListener('pointermove', move);
        c.chart.addEventListener('pointerleave', () => { state.hover.delete(id); applyHover(c, id); });
        c.chart.tabIndex = 0;
        c.chart.addEventListener('focus', () => { state.hover.set(id, { latest: true }); applyHover(c, id); });
        c.chart.addEventListener('blur', () => { state.hover.delete(id); applyHover(c, id); });
        c.id = id;
    }

    function applyHover(c) {
        const g = c.geom;
        const cross = c.chart.querySelector('.tp-cross');
        const h = state.hover.get(c.id);
        if (!g || !cross || !h) {
            if (cross) { cross.setAttribute('visibility', 'hidden'); }
            c.tooltip.hidden = true;
            return;
        }

        // Snap to the nearest sample that has data.
        let best = -1, bestDist = Infinity;
        for (let i = g.range.first; i < g.times.length; i++) {
            if (g.series.in[i] == null && g.series.out[i] == null) { continue; }
            const d = h.latest ? g.times.length - i : Math.abs(g.x(g.times[i]) - h.px);
            if (d < bestDist) { best = i; bestDist = d; }
        }
        if (best < 0) { cross.setAttribute('visibility', 'hidden'); c.tooltip.hidden = true; return; }

        const px = g.x(g.times[best]);
        const [lineEl, dotIn, dotOut, dotOps] = cross.children;
        lineEl.setAttribute('x1', px); lineEl.setAttribute('x2', px);
        const opsValue = g.y2 ? g.series.ops[best] : null;
        for (const [dot, v, scale] of [[dotIn, g.series.in[best], g.y], [dotOut, g.series.out[best], g.y], [dotOps, opsValue, g.y2]]) {
            dot.setAttribute('visibility', v == null ? 'hidden' : 'visible');
            if (v != null) { dot.setAttribute('cx', px); dot.setAttribute('cy', scale(v)); }
        }
        cross.setAttribute('visibility', 'visible');

        const [inLabel, outLabel] = DIRECTION_LABELS[g.series.kind] || DIRECTION_LABELS.mixed;
        const tip = c.tooltip;
        tip.replaceChildren(el('div', 'tp-tip-time', fmtTime(g.times[best])));
        const rows = [['in', fmtRate(g.series.in[best]), inLabel], ['out', fmtRate(g.series.out[best]), outLabel]];
        if (g.y2) { rows.push(['ops', opsValue == null ? '-' : Math.round(opsValue).toLocaleString(), 'IOPS']); }
        for (const [dir, value, label] of rows) {
            const row = el('div', 'tp-tip-row');
            row.append(el('i', `tp-key tp-key-${dir}`), el('strong', null, value), el('span', 'text-body-secondary', label));
            tip.append(row);
        }
        tip.hidden = false;
        const left = px + 14 + 170 > g.width ? px - 14 - 170 : px + 14;
        tip.style.left = `${Math.max(0, left)}px`;
    }

    // ---------- page ----------

    function syncCards(container, list, times) {
        const seen = new Set();
        list.forEach((s, i) => {
            const key = `${container.id}:${s.id}`;
            seen.add(key);
            let c = cards.get(key);
            if (!c) { c = createCard(s); c.id = s.id; cards.set(key, c); }
            // Keep server order, but only move a card when it is out of place: re-adding every
            // card each second made the page collapse for a moment and jump back to the top.
            const at = container.children[i] ?? null;
            if (at !== c.card) { container.insertBefore(c.card, at); }
            updateCard(c, s, times);
        });
        for (const [key, c] of cards) {
            if (key.startsWith(`${container.id}:`) && !seen.has(key)) { c.card.remove(); cards.delete(key); }
        }
    }

    function render() {
        const d = state.data;
        if (!d) { return; }

        $('tp-error').hidden = !d.error;
        $('tp-error').textContent = d.error || '';

        const times = d.times;
        const range = windowRange(times);

        // Tiles add up devices only: groups would count the same bytes again.
        let inNow = 0, outNow = 0, peak = 0, peakAt = null, total = 0, any = false;
        const present = d.devices.filter(s => s.present);
        for (const s of present) {
            const si = stats(s.in, range.first).now, so = stats(s.out, range.first).now;
            if (si != null || so != null) { any = true; }
            inNow += si ?? 0; outNow += so ?? 0;
        }
        for (let i = range.first; i < times.length; i++) {
            const sum = d.devices.reduce((a, s) => a + (s.in[i] ?? 0) + (s.out[i] ?? 0), 0);
            if (sum > peak) { peak = sum; peakAt = times[i]; }
        }
        d.devices.forEach(s => { total += s.totalIn + s.totalOut; });

        $('tp-tile-in').textContent = any ? fmtRate(inNow) : '-';
        $('tp-tile-out').textContent = any ? fmtRate(outNow) : '-';
        $('tp-tile-peak').textContent = d.devices.length ? fmtRate(peak) : '-';
        $('tp-tile-peak-sub').textContent = peakAt ? `at ${fmtTime(peakAt)}, both directions` : 'both directions combined';
        $('tp-tile-total').textContent = d.devices.length ? fmtBytes(total) : '-';
        $('tp-tile-total-sub').textContent = d.startedAt ? `since ${fmtTime(d.startedAt)}` : 'since monitoring started';

        $('tp-empty').hidden = d.devices.length > 0;
        syncCards($('tp-devices'), d.devices, times);

        const groups = mergeChains(d.groups);
        $('tp-groups-section').hidden = groups.length === 0;
        syncCards($('tp-groups'), groups, times);

        $('tp-unmeasured-section').hidden = d.unmeasured.length === 0;
        const chipsKey = JSON.stringify(d.unmeasured);
        if (state.chipsKey !== chipsKey) {
            state.chipsKey = chipsKey;
            $('tp-unmeasured').replaceChildren(...d.unmeasured.map(u => {
                const chip = el('span', 'tp-chip');
                chip.append(icon(u.icon), document.createTextNode(u.label));
                return chip;
            }));
        }
    }

    // A controller › dock › hub chain carrying exactly the same devices would draw the same chart
    // three times: keep the outermost one and name the others it includes.
    function mergeChains(groups) {
        const kept = [];
        for (const g of groups) {
            const outer = kept.find(k => k.deviceCount === g.deviceCount
                && g.path === [k.path, k.label, ...k.covers].filter(Boolean).join(' › '));
            if (outer) { outer.covers.push(g.label); }
            else { kept.push({ ...g, covers: [] }); }
        }
        return kept;
    }

    // Every series must have exactly one value per timestamp: the chart walks `times`, the stats walk
    // the values, and a mismatch makes them disagree. Line each series up on its newest sample.
    function align(d) {
        const n = d.times.length;
        const fit = values => values.length === n ? values
            : values.length > n ? values.slice(values.length - n)
            : Array(n - values.length).fill(null).concat(values);
        for (const s of [...d.devices, ...d.groups]) {
            s.in = fit(s.in);
            s.out = fit(s.out);
            if (Array.isArray(s.ops)) { s.ops = fit(s.ops); }
        }
        return d;
    }

    function setStatus(text, live) {
        $('tp-status').textContent = text;
        $('tp-dot').classList.toggle('live', !!live);
        document.querySelector('.tp-root').classList.toggle('tp-stale', !live);
    }

    async function poll() {
        try {
            const res = await fetch('api/throughput', { cache: 'no-store' });
            if (!res.ok) { throw new Error(res.statusText); }
            state.data = align(await res.json());
            state.failures = 0;
            const n = state.data.times.length;
            setStatus(n < 2 ? 'Collecting the first samples…' : `Live · updated ${fmtTime(state.data.times[n - 1])}`, true);
            render();
            restoreScroll();
        } catch {
            state.failures++;
            setStatus('Connection lost, retrying…', false);  // keep the last frame, dimmed
        } finally {
            setTimeout(poll, POLL_MS);
        }
    }

    // ---------- keep the reader's place across a reload (F5) ----------
    // The charts only exist after the first answer from the server, so the browser's own scroll
    // restoration finds a short page and lands at the top. Remember the place ourselves and
    // return to it once the cards are drawn. Storage can be unavailable: then this does nothing.

    const STORE = { scroll: 'tb5star.throughput.scroll', window: 'tb5star.throughput.window' };
    const store = {
        get(k) { try { return sessionStorage.getItem(k); } catch { return null; } },
        set(k, v) { try { sessionStorage.setItem(k, String(v)); } catch { /* ignore */ } },
    };
    if ('scrollRestoration' in history) { history.scrollRestoration = 'manual'; }

    let pendingScroll = Number(store.get(STORE.scroll)) || 0;
    function restoreScroll() {
        if (!pendingScroll) { return; }
        window.scrollTo(0, pendingScroll);
        pendingScroll = 0;
    }

    let saveQueued = false;
    window.addEventListener('scroll', () => {
        if (saveQueued || pendingScroll) { return; }
        saveQueued = true;
        requestAnimationFrame(() => { saveQueued = false; store.set(STORE.scroll, Math.round(window.scrollY)); });
    }, { passive: true });

    const savedWindow = store.get(STORE.window);
    document.querySelectorAll('input[name="tp-window"]').forEach(r => {
        if (savedWindow && r.value === savedWindow) { r.checked = true; state.windowMs = Number(r.value); }
        r.addEventListener('change', () => {
            state.windowMs = Number(r.value);
            store.set(STORE.window, r.value);
            render();
        });
    });
    window.addEventListener('resize', render);

    poll();
})();
