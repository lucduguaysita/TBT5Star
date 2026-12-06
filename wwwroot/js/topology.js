// Draws the USB star topology: the host at the centre, controllers on the first ring,
// and everything connected to them on rings further out.
(() => {
    'use strict';

    const SVG_NS = 'http://www.w3.org/2000/svg';
    const ARC_PER_NODE = 135;   // px of ring each node needs so labels don't collide
    const MIN_RING_STEP = 170;  // px between rings
    const NODE_RADIUS = { 0: 36, 1: 24 };
    const DEVICE_RADIUS = 26;
    const LABEL_CHARS = 18;
    const MAX_SCALE = 2.5;
    const MIN_SCALE = 0.2;

    const dataEl = document.getElementById('topology-data');
    const canvas = document.getElementById('topology');
    if (!dataEl || !canvas) { return; }

    let data = JSON.parse(dataEl.textContent);
    const showEmpty = document.getElementById('topo-show-empty');
    let scale = null;   // px per layout unit; null = fit to the window
    let center = null;  // layout point shown in the middle of the canvas; null = middle of the drawing
    let bounds = { x: 0, y: 0, width: 0, height: 0 };

    // Nodes some dock has a path from (a controller carrying one of its USB hubs): never "empty".
    function feeders(n, into = new Set()) {
        (n.paths || []).forEach(p => into.add(p.from));
        (n.children || []).forEach(c => feeders(c, into));
        return into;
    }

    // Copy the tree with depth info, hiding controllers with nothing plugged in unless asked.
    function prepare(node, depth, feeding = feeders(node)) {
        const children = (node.children || [])
            .filter(c => depth !== 0 || showEmpty.checked || (c.children && c.children.length > 0) || feeding.has(c.id))
            .map(c => prepare(c, depth + 1, feeding));
        const n = { ...node, depth, children };
        children.forEach(c => { c.parent = n; });
        return n;
    }

    // How much angle (at a ring step of 1px) a subtree needs: enough for its own node
    // on its ring, or for all its descendants, whichever is more.
    function measure(n) {
        const sum = n.children.reduce((s, c) => s + measure(c), 0);
        n.need = n.depth === 0 ? sum : Math.max(sum, ARC_PER_NODE / n.depth);
        return n.need;
    }

    function place(n, a0, a1, step) {
        n.angle = (a0 + a1) / 2;
        n.radius = n.depth * step;
        n.x = n.radius * Math.cos(n.angle);
        n.y = n.radius * Math.sin(n.angle);

        const total = n.children.reduce((s, c) => s + c.need, 0);
        let a = a0;
        for (const c of n.children) {
            const span = (a1 - a0) * (c.need / total);
            place(c, a, a + span, step);
            a += span;
        }
    }

    // A controller that only feeds a dock (the USB4 host's own xHCI, through which the dock's USB 3 is tunneled)
    // is part of the USB4 controller: put it right beside the USB4 host router instead of in a slot of its own.
    function tuckFeeders(root) {
        const nodes = all(root);
        const taken = new Map(); // USB4 host router -> feeders put beside it on each side
        for (const f of root.children.filter(c => c.children.length === 0)) {
            const dock = nodes.find(n => (n.paths || []).some(p => p.from === f.id));
            let host = dock;
            while (host && host.depth > 1) { host = host.parent; }
            if (!host || host === f) { continue; }
            const side = Math.sign(normalize(f.angle - host.angle)) || 1;
            const key = `${host.id}|${side}`;
            const k = (taken.get(key) ?? 0) + 1;
            taken.set(key, k);
            f.angle = host.angle + side * k * Math.max(0.42, 110 / f.radius); // ~110px apart, room for the labels
            f.x = f.radius * Math.cos(f.angle);
            f.y = f.radius * Math.sin(f.angle);
        }
    }

    function normalize(a) {
        while (a > Math.PI) { a -= 2 * Math.PI; }
        while (a < -Math.PI) { a += 2 * Math.PI; }
        return a;
    }

    // Line colour: the speed of the link into the child, red (slowest) to blue (fastest).
    // Tier upper bounds in bit/s; must match the topo-speed-N colours, the legend on the page
    // and LinkSpeeds.SpeedTier / GenerationBits (the arrows on the Devices page).
    const SPEED_TIERS = [12e6, 480e6, 5e9, 10e9, 20e9, Infinity];
    // A controller's own link isn't measured: use what its generation can do.
    const GEN_SPEED = { 1: 12e6, 2: 480e6, 3: 5e9, 4: 40e9 };
    function speedTier(n) {
        const bits = n.linkBits ?? GEN_SPEED[n.gen];
        if (!bits) { return 'unknown'; }
        return SPEED_TIERS.findIndex(max => bits <= max * 1.01);
    }

    function all(n, into = []) {
        into.push(n);
        n.children.forEach(c => all(c, into));
        return into;
    }

    function el(name, attrs = {}, parent = null) {
        const e = document.createElementNS(SVG_NS, name);
        for (const [k, v] of Object.entries(attrs)) { e.setAttribute(k, v); }
        if (parent) { parent.appendChild(e); }
        return e;
    }

    function wrap(text) {
        const words = (text || '').trim().split(/\s+/);
        const lines = [''];
        for (const w of words) {
            const cur = lines[lines.length - 1];
            if (!cur) { lines[lines.length - 1] = w; }
            else if ((cur + ' ' + w).length <= LABEL_CHARS) { lines[lines.length - 1] = cur + ' ' + w; }
            else { lines.push(w); }
        }
        if (lines.length > 2) {
            lines.length = 2;
            lines[1] = lines[1].slice(0, LABEL_CHARS - 1) + '…';
        }
        return lines.map(l => (l.length > LABEL_CHARS + 2 ? l.slice(0, LABEL_CHARS) + '…' : l));
    }

    // Curved spoke from parent to child that bends along the rings, like d3.linkRadial.
    function spoke(p, c) {
        if (p.depth === 0) { return `M0,0L${c.x},${c.y}`; }
        const mid = (p.radius + c.radius) / 2;
        const c1 = [mid * Math.cos(p.angle), mid * Math.sin(p.angle)];
        const c2 = [mid * Math.cos(c.angle), mid * Math.sin(c.angle)];
        return `M${p.x},${p.y}C${c1}  ${c2} ${c.x},${c.y}`;
    }

    // The points of the line from p to c (see spoke), shifted sideways by `offset` px: one wire inside a cable.
    function strand(p, c, offset, steps = 24) {
        const mid = (p.radius + c.radius) / 2;
        const P = [[p.x, p.y],
            p.depth === 0 ? [p.x, p.y] : [mid * Math.cos(p.angle), mid * Math.sin(p.angle)],
            p.depth === 0 ? [c.x, c.y] : [mid * Math.cos(c.angle), mid * Math.sin(c.angle)],
            [c.x, c.y]];
        const points = [];
        for (let i = 0; i <= steps; i++) {
            const t = i / steps, u = 1 - t;
            const w = [u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t];
            const dw = [-3 * u * u, 3 * u * u - 6 * u * t, 6 * u * t - 3 * t * t, 3 * t * t];
            const x = w.reduce((s, k, j) => s + k * P[j][0], 0), y = w.reduce((s, k, j) => s + k * P[j][1], 0);
            const dx = dw.reduce((s, k, j) => s + k * P[j][0], 0), dy = dw.reduce((s, k, j) => s + k * P[j][1], 0);
            const len = Math.hypot(dx, dy) || 1;
            points.push([(x - dy / len * offset).toFixed(1), (y + dx / len * offset).toFixed(1)]);
        }
        return points;
    }

    // A dock's other paths (its USB 3 / USB 2 hubs, which Windows lists under other controllers) run inside its one
    // cable: from their controller, around inside the ring, to where the cable starts, then along the cable as a wire.
    function dockPath(from, dock, lane, offset) {
        const start = dock.parent;
        const wire = strand(start, dock, offset);
        let d;
        const delta = normalize(start.angle - from.angle);
        if (from === start || Math.abs(delta) < 0.02) {
            d = `M${from.x},${from.y}L${wire[0]}`;
        } else {
            const r = (from.depth === start.depth ? from.radius * 0.62 : (from.radius + start.radius) / 2) + lane * 6;
            const turn = Math.sign(delta) * Math.min(0.12, Math.abs(delta) / 3);
            const at = (a) => `${r * Math.cos(a)},${r * Math.sin(a)}`;
            d = `M${from.x},${from.y}Q${at(from.angle)} ${at(from.angle + turn)}`
                + `A${r},${r} 0 0 ${delta > 0 ? 1 : 0} ${at(start.angle - turn)}`
                + `Q${at(start.angle)} ${wire[0]}`;
        }
        return d + wire.slice(1).map(p => `L${p}`).join('');
    }

    const BOX = { w: 76, h: 54 }; // a dock's box, around its icon

    function render() {
        const root = prepare(data, 0);
        const total = measure(root);
        const step = Math.max(MIN_RING_STEP, total / (2 * Math.PI));
        place(root, -Math.PI / 2, 1.5 * Math.PI, step);
        tuckFeeders(root);
        const nodes = all(root);

        // Frame the nodes, but never less than the first ring, so the host stays the
        // visual centre; leave room for labels under and beside the outer nodes.
        const pad = { x: 95, top: 45, bottom: 75 };
        const minX = Math.min(-step, ...nodes.map(n => n.x)) - pad.x;
        const maxX = Math.max(step, ...nodes.map(n => n.x)) + pad.x;
        const minY = Math.min(-step, ...nodes.map(n => n.y)) - pad.top;
        const maxY = Math.max(step, ...nodes.map(n => n.y)) + pad.bottom;
        bounds = { x: minX, y: minY, width: maxX - minX, height: maxY - minY };

        const svg = el('svg', {
            role: 'img',
            'aria-label': 'USB topology centred on this computer',
        });

        // Guide rings, one per level, each in a lightly shaded band (alternating) so a level reads as one
        // circle even where the line is hidden behind nodes. Bands go outermost first; each smaller disc
        // covers the middle of the one before, leaving a ring of it.
        const maxDepth = Math.max(...nodes.map(n => n.depth));
        for (let d = maxDepth; d >= 1; d--) {
            el('circle', { r: (d + 0.5) * step, class: `topo-band ${d % 2 ? 'odd' : 'even'}` }, svg);
        }
        if (maxDepth >= 1) { el('circle', { r: 0.5 * step, class: 'topo-band centre' }, svg); }
        for (let d = 1; d <= maxDepth; d++) {
            el('circle', { r: d * step, class: 'topo-ring' }, svg);
        }

        const edges = el('g', {}, svg);
        const hits = []; // hover areas go on top of every line, so a neighbour never hides one
        for (const n of nodes) {
            for (const c of n.children) {
                const d = spoke(n, c);
                // A cable the USB4 driver identified: a halo under the line, and its details on hover.
                if (c.cable) {
                    el('path', { d, class: `topo-cable-halo topo-speed-${speedTier(c)}${c.cable.needsAttention ? ' attention' : ''}` }, edges);
                }
                el('path', {
                    d,
                    class: `topo-edge topo-speed-${speedTier(c)}${c.tunneled ? ' tunneled' : ''}${n.depth === 0 ? ' trunk' : ''}${c.cable ? ' cable' : ''}`,
                }, edges);
                if (c.cable) { hits.push({ d, child: c }); }
            }
        }
        // Every other path into a dock: the USB 3 and USB 2 halves of its hubs, from the controllers Windows lists
        // them under. They all run in the dock's one cable.
        const byId = new Map(nodes.map(n => [n.id, n]));
        for (const c of nodes.filter(n => n.paths)) {
            c.paths.forEach((path, i) => {
                const from = byId.get(path.from);
                if (!from || !c.parent) { return; }
                // Wires either side of the cable's centre line, inside its halo first.
                const offset = (i % 2 ? 1 : -1) * (5 + 4 * Math.floor(i / 2));
                const d = dockPath(from, c, i - (c.paths.length - 1) / 2, offset);
                el('path', { d, class: `topo-edge topo-dock-path topo-speed-${speedTier({ linkBits: path.linkBits, gen: from.gen })}` }, edges);
                hits.push({ d, title: `${path.description}\nOne of the paths inside the cable to ${c.label}` });
            });
        }
        for (const { d, child, title } of hits) {
            const hit = el('path', { d, class: 'topo-edge-hit', tabindex: '0' }, edges);
            el('title', {}, hit).textContent = title ?? `USB4 cable to ${child.label}\n${child.cable.description}`;
        }
        const legend = document.getElementById('topo-cable-legend');
        if (legend) { legend.hidden = !hits.some(h => h.child); }
        const boxLegend = document.getElementById('topo-dock-legend');
        if (boxLegend) { boxLegend.hidden = !nodes.some(n => n.box); }

        for (const n of nodes) {
            const r = NODE_RADIUS[n.depth] ?? DEVICE_RADIUS;
            const g = el('g', {
                class: `topo-node topo-gen-${n.gen} depth-${Math.min(n.depth, 2)}`,
                transform: `translate(${n.x},${n.y})`,
                tabindex: '0',
                'data-id': n.id,
            }, svg);
            el('title', {}, g).textContent = `${n.label}\n${n.detail}`;
            // A dock is a box: everything behind it, however Windows reaches it, is inside that one box.
            const half = n.box ? BOX.h / 2 : r;
            if (n.box) {
                el('rect', { x: -BOX.w / 2, y: -BOX.h / 2, width: BOX.w, height: BOX.h, rx: 10, class: 'topo-disc topo-box' }, g);
            } else {
                el('circle', { r, class: 'topo-disc' }, g);
            }
            const icon = r * 1.15;
            el('use', { href: `#${n.icon}`, x: -icon / 2, y: -icon / 2, width: icon, height: icon, class: 'topo-icon' }, g);

            const text = el('text', { y: half + 15, class: 'topo-label' }, g);
            const lines = wrap(n.label);
            lines.forEach((line, i) => {
                el('tspan', { x: 0, dy: i === 0 ? 0 : 13 }, text).textContent = line;
            });
            let below = half + 15 + lines.length * 13;
            if (n.carries?.length) {
                el('text', { y: below, class: 'topo-carries' }, g).textContent = n.carries.join(' · ');
                below += 13;
            }
            g.dataset.rateY = below;
        }

        canvas.replaceChildren(svg);
        sizeCanvas();
        applyScale();
        showRates();
    }

    // ---------- live rates (from the same sampler as the Throughput page) ----------

    let rates = new Map();

    function formatRate(v) {
        const units = ['B/s', 'KB/s', 'MB/s', 'GB/s'];
        let i = 0;
        while (v >= 1000 && i < units.length - 1) { v /= 1000; i++; }
        return `${v.toFixed(i === 0 || v >= 100 ? 0 : 1)} ${units[i]}`;
    }

    function latest(values) {
        for (let i = values.length - 1; i >= 0 && i >= values.length - 3; i--) {
            if (values[i] != null) { return values[i]; }
        }
        return null;
    }

    function showRates() {
        canvas.querySelectorAll('.topo-node').forEach(g => {
            const rate = rates.get(g.dataset.id);
            let text = g.querySelector('.topo-rate');
            let temp = g.querySelector('.topo-temp');
            const throttlingNow = rate?.throttling?.now;
            if (!rate?.heat && !throttlingNow) { temp?.remove(); }
            else {
                if (!temp) { temp = el('text', { y: Number(g.dataset.rateY) + 13 }, g); }
                const level = throttlingNow ? 'tb5-heat-critical' : rate.heat.className;
                temp.setAttribute('class', `topo-temp ${level}`);
                temp.textContent = [rate.heat?.text, throttlingNow ? 'THROTTLING' : null].filter(Boolean).join(' · ');
            }
            if (!rate) { text?.remove(); return; }
            if (!text) {
                text = el('text', { y: g.dataset.rateY, class: 'topo-rate' }, g);
            }
            text.textContent = rate.in == null && rate.out == null
                ? 'measuring…'
                : `↓ ${formatRate(rate.in ?? 0)}  ↑ ${formatRate(rate.out ?? 0)}`;
        });
    }

    async function pollRates() {
        try {
            const res = await fetch('api/throughput', { cache: 'no-store' });
            if (res.ok) {
                const d = await res.json();
                rates = new Map();
                for (const s of [...d.devices, ...d.groups]) {
                    if (s.present) { rates.set(s.id, { in: latest(s.in), out: latest(s.out), heat: window.tb5Heat?.(s), throttling: window.tb5Throttle?.(s) }); }
                }
                showRates();
            }
        } catch { /* keep the last rates; try again next round */ }
        setTimeout(pollRates, 2000);
    }

    // ---------- view: the canvas is a fixed window onto the drawing, moved by viewBox ----------

    function fitScale() {
        const w = canvas.clientWidth, h = canvas.clientHeight;
        return Math.min(1.2, w / bounds.width, h / bounds.height);
    }

    // Fill the window down to the help line and the footer, so the whole page shows without scrolling
    // and the drawing gets all the room there is (at least 320px).
    function sizeCanvas() {
        const top = canvas.getBoundingClientRect().top + window.scrollY;
        const help = canvas.nextElementSibling;
        const helpStyle = help ? getComputedStyle(help) : null;
        const helpHeight = help ? help.offsetHeight + parseFloat(helpStyle.marginTop) + parseFloat(helpStyle.marginBottom) : 0;
        const body = getComputedStyle(document.body);
        const main = getComputedStyle(canvas.closest('main') || document.body);
        const below = helpHeight + parseFloat(main.paddingBottom) + parseFloat(body.marginBottom) + 2;
        canvas.style.height = `${Math.round(Math.max(320, window.innerHeight - top - below))}px`;
    }

    function applyScale() {
        const svg = canvas.querySelector('svg');
        if (!svg) { return; }
        const s = scale ?? fitScale();
        const c = center ?? { x: bounds.x + bounds.width / 2, y: bounds.y + bounds.height / 2 };
        const w = canvas.clientWidth / s, h = canvas.clientHeight / s;
        svg.setAttribute('viewBox', `${c.x - w / 2} ${c.y - h / 2} ${w} ${h}`);
    }

    function zoomBy(f) {
        scale = Math.min(MAX_SCALE, Math.max(MIN_SCALE, (scale ?? fitScale()) * f));
        applyScale();
    }

    // Drag with the left mouse button (or a finger) to move the view.
    let drag = null;
    canvas.addEventListener('pointerdown', e => {
        if (e.button !== 0) { return; }
        const s = scale ?? fitScale();
        const c = center ?? { x: bounds.x + bounds.width / 2, y: bounds.y + bounds.height / 2 };
        drag = { id: e.pointerId, x: e.clientX, y: e.clientY, s, c };
        canvas.setPointerCapture(e.pointerId);
        canvas.classList.add('dragging');
        e.preventDefault();
    });
    canvas.addEventListener('pointermove', e => {
        if (!drag || e.pointerId !== drag.id) { return; }
        if (scale === null) { scale = drag.s; } // freeze the zoom once the user takes control
        center = { x: drag.c.x - (e.clientX - drag.x) / drag.s, y: drag.c.y - (e.clientY - drag.y) / drag.s };
        applyScale();
    });
    const endDrag = e => {
        if (!drag || e.pointerId !== drag.id) { return; }
        drag = null;
        canvas.classList.remove('dragging');
    };
    canvas.addEventListener('pointerup', endDrag);
    canvas.addEventListener('pointercancel', endDrag);

    // Scroll wheel zooms around the point under the pointer, like a map.
    canvas.addEventListener('wheel', e => {
        e.preventDefault(); // zoom the drawing, not scroll the page
        const s = scale ?? fitScale();
        const c = center ?? { x: bounds.x + bounds.width / 2, y: bounds.y + bounds.height / 2 };
        const rect = canvas.getBoundingClientRect();
        const dx = e.clientX - rect.left - canvas.clientWidth / 2;
        const dy = e.clientY - rect.top - canvas.clientHeight / 2;
        const point = { x: c.x + dx / s, y: c.y + dy / s };    // layout point under the pointer

        const lines = e.deltaMode === 1 ? 40 : e.deltaMode === 2 ? 800 : 1; // line / page scrolling to px
        const next = Math.min(MAX_SCALE, Math.max(MIN_SCALE, s * Math.exp(-e.deltaY * lines * 0.0015)));
        scale = next;
        center = { x: point.x - dx / next, y: point.y - dy / next }; // keep that point under the pointer
        applyScale();
    }, { passive: false });

    document.getElementById('topo-zoom-in')?.addEventListener('click', () => zoomBy(1.25));
    document.getElementById('topo-zoom-out')?.addEventListener('click', () => zoomBy(0.8));

    // The switch only matters when some controller has nothing plugged in: say how many, and grey it
    // out when there are none (otherwise it looks broken on a PC where every port is in use).
    function updateEmptySwitch() {
        const feeding = feeders(data);
        const emptyCount = (data.children || []).filter(c => (!c.children || c.children.length === 0) && !feeding.has(c.id)).length;
        const emptyLabel = document.querySelector('label[for="topo-show-empty"]');
        if (emptyLabel) {
            emptyLabel.textContent = `Show empty controllers (${emptyCount})`;
        }
        showEmpty.disabled = emptyCount === 0;
        const box = showEmpty.closest('.form-check');
        if (emptyCount === 0) { box?.setAttribute('title', 'Every USB controller has something connected'); }
        else { box?.removeAttribute('title'); }
    }

    // A device arrived or left: redraw from a fresh snapshot, keeping the zoom and position.
    // (site.js, which defines tb5Devices, loads after this script.)
    addEventListener('DOMContentLoaded', () => window.tb5Devices?.onChange(async () => {
        const res = await fetch('?handler=Data', { cache: 'no-store' });
        if (!res.ok) { return; }
        const fresh = await res.json();
        if (fresh.error || !fresh.topology) { location.reload(); return; }
        data = fresh.topology;
        const time = document.getElementById('topo-snapshot-time');
        if (time) { time.textContent = fresh.collectedAt; }
        updateEmptySwitch();
        render();
    }));
    document.getElementById('topo-zoom-fit')?.addEventListener('click', () => { scale = null; center = null; applyScale(); });
    showEmpty.addEventListener('change', () => { scale = null; center = null; render(); });
    window.addEventListener('resize', () => { sizeCanvas(); applyScale(); });

    updateEmptySwitch();
    render();
    pollRates();
})();
