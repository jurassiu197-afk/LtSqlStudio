'use strict';

import { h, svg, formatNumber } from './core.js';

/* =====================================================================
   Nedideli SVG grafikai administratoriaus apžvalgai (be bibliotekų).
   Spalvos imamos iš CSS klasių (.c-amber, .c-tide ...), todėl jos
   keičiasi kartu su tema.
   ===================================================================== */

let uid = 0;

/**
 * Grafikas piešiamas pagal tikrą konteinerio plotį (1 SVG vienetas = 1 piks.),
 * todėl užrašai visur vienodo dydžio. Pasikeitus pločiui grafikas perpiešiamas.
 */
function responsive(build, options) {
  const host = h('div', { class: 'chart-host' });
  let drawn = 0;

  const draw = () => {
    const width = Math.round(host.clientWidth) || 560;
    if (drawn && Math.abs(width - drawn) < 24) return;
    drawn = width;
    host.replaceChildren(build(options, Math.max(260, width)));
  };

  draw();
  if (typeof ResizeObserver !== 'undefined') {
    let timer = 0;
    new ResizeObserver(() => { clearTimeout(timer); timer = setTimeout(draw, 120); }).observe(host);
  }
  return host;
}

export const lineChart = (options) => responsive(buildLine, options);
export const barChart = (options) => responsive(buildBar, options);

function niceMax(value) {
  if (value <= 4) return 4;
  const pow = Math.pow(10, Math.floor(Math.log10(value)));
  const n = value / pow;
  const step = n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10;
  return step * pow;
}

function tipBox(wrapper) {
  const tip = h('div', { class: 'chart-tip', hidden: true, role: 'presentation' });
  wrapper.append(tip);
  return {
    show(lines, x, y) {
      tip.replaceChildren(...lines.map((line) => h('div', {}, line)));
      tip.hidden = false;
      const box = wrapper.getBoundingClientRect();
      const left = Math.min(Math.max(8, x - tip.offsetWidth / 2), box.width - tip.offsetWidth - 8);
      tip.style.left = left + 'px';
      tip.style.top = Math.max(0, y - tip.offsetHeight - 14) + 'px';
    },
    hide() { tip.hidden = true; },
  };
}

/**
 * Linijinis grafikas su užpildyta sritimi.
 * labels: ašies užrašai, series: [{ name, values, cls }]
 */
function buildLine({ labels, series, height = 230, caption }, W) {
  const H = height;
  const pad = { l: 36, r: 12, t: 12, b: 26 };
  const innerW = W - pad.l - pad.r;
  const innerH = H - pad.t - pad.b;
  const max = niceMax(Math.max(1, ...series.flatMap((s) => s.values)));
  const stepX = labels.length > 1 ? innerW / (labels.length - 1) : innerW;
  const x = (i) => pad.l + i * stepX;
  const y = (v) => pad.t + innerH - (v / max) * innerH;
  const id = `lc${++uid}`;

  const root = svg('svg', {
    viewBox: `0 0 ${W} ${H}`, class: 'chart-svg', role: 'img',
    'aria-label': caption || 'Grafikas',
  });

  const defs = svg('defs', {}, ...series.map((s, i) =>
    svg('linearGradient', { id: `${id}-${i}`, x1: 0, y1: 0, x2: 0, y2: 1 },
      svg('stop', { offset: '0', class: `stop-top ${s.cls}` }),
      svg('stop', { offset: '1', class: `stop-bottom ${s.cls}` }))));
  root.append(defs);

  // tinklelis
  for (let i = 0; i <= 4; i++) {
    const value = (max / 4) * i;
    root.append(
      svg('line', { x1: pad.l, x2: W - pad.r, y1: y(value), y2: y(value), class: 'grid' }),
      svg('text', { x: pad.l - 8, y: y(value) + 4, class: 'axis', 'text-anchor': 'end' }, formatNumber(Math.round(value))));
  }

  const every = Math.ceil(labels.length / 7);
  labels.forEach((label, i) => {
    if (i % every !== 0 && i !== labels.length - 1) return;
    root.append(svg('text', { x: x(i), y: H - 6, class: 'axis', 'text-anchor': 'middle' }, label.slice(5).replace('-', '.')));
  });

  series.forEach((s, i) => {
    const points = s.values.map((v, k) => [x(k), y(v)]);
    const line = points.map(([px, py], k) => `${k === 0 ? 'M' : 'L'}${px.toFixed(1)},${py.toFixed(1)}`).join(' ');
    const area = `${line} L${x(points.length - 1).toFixed(1)},${pad.t + innerH} L${x(0).toFixed(1)},${pad.t + innerH} Z`;
    root.append(
      svg('path', { d: area, fill: `url(#${id}-${i})`, class: 'area' }),
      svg('path', { d: line, pathLength: 1, class: `line ${s.cls}` }));
  });

  // vertikali gairė ir taškai užvedus pelę
  const guide = svg('line', { y1: pad.t, y2: pad.t + innerH, class: 'guide', style: { opacity: 0 } });
  const dots = series.map((s) => svg('circle', { r: 4, class: `dot ${s.cls}`, style: { opacity: 0 } }));
  root.append(guide, ...dots);

  const wrapper = h('div', { class: 'chart' }, root);
  const tip = tipBox(wrapper);

  const hit = svg('rect', { x: pad.l, y: pad.t, width: innerW, height: innerH, fill: 'transparent' });
  hit.addEventListener('pointermove', (e) => {
    const box = root.getBoundingClientRect();
    const scale = box.width / W;
    const relative = (e.clientX - box.left) / scale - pad.l;
    const index = Math.min(labels.length - 1, Math.max(0, Math.round(relative / stepX)));

    guide.setAttribute('x1', x(index));
    guide.setAttribute('x2', x(index));
    guide.style.opacity = 1;
    dots.forEach((dot, k) => {
      dot.setAttribute('cx', x(index));
      dot.setAttribute('cy', y(series[k].values[index]));
      dot.style.opacity = 1;
    });

    const date = new Date(labels[index]).toLocaleDateString('lt-LT', { month: 'long', day: 'numeric' });
    tip.show([date, ...series.map((s) => `${s.name}: ${formatNumber(s.values[index])}`)],
      x(index) * scale, y(Math.max(...series.map((s) => s.values[index]))) * scale);
  });
  hit.addEventListener('pointerleave', () => {
    guide.style.opacity = 0;
    dots.forEach((d) => { d.style.opacity = 0; });
    tip.hide();
  });
  root.append(hit);

  return wrapper;
}

/** Stulpelinė diagrama (pvz., registracijos per dieną). */
function buildBar({ labels, values, cls = 'c-tide', height = 160, unit = '' }, W) {
  const H = height;
  const pad = { l: 36, r: 12, t: 10, b: 26 };
  const innerW = W - pad.l - pad.r;
  const innerH = H - pad.t - pad.b;
  const max = niceMax(Math.max(1, ...values));
  const slot = innerW / labels.length;
  const barW = Math.min(26, slot * 0.62);

  const root = svg('svg', { viewBox: `0 0 ${W} ${H}`, class: 'chart-svg', role: 'img', 'aria-label': 'Stulpelinė diagrama' });

  for (let i = 0; i <= 2; i++) {
    const value = (max / 2) * i;
    const yy = pad.t + innerH - (value / max) * innerH;
    root.append(
      svg('line', { x1: pad.l, x2: W - pad.r, y1: yy, y2: yy, class: 'grid' }),
      svg('text', { x: pad.l - 8, y: yy + 4, class: 'axis', 'text-anchor': 'end' }, formatNumber(Math.round(value))));
  }

  const wrapper = h('div', { class: 'chart' }, root);
  const tip = tipBox(wrapper);
  const every = Math.ceil(labels.length / 7);

  values.forEach((value, i) => {
    const bh = (value / max) * innerH;
    const bx = pad.l + slot * i + (slot - barW) / 2;
    const bar = svg('rect', {
      x: bx, y: pad.t + innerH - bh, width: barW, height: Math.max(bh, value > 0 ? 2 : 0), rx: 4,
      class: `bar ${cls}`, style: { animationDelay: `${i * 35}ms` },
    });
    bar.addEventListener('pointerenter', () => {
      const box = root.getBoundingClientRect();
      const scale = box.width / W;
      const date = new Date(labels[i]).toLocaleDateString('lt-LT', { month: 'long', day: 'numeric' });
      tip.show([date, `${formatNumber(value)}${unit}`], (bx + barW / 2) * scale, (pad.t + innerH - bh) * scale);
    });
    bar.addEventListener('pointerleave', () => tip.hide());
    root.append(bar);

    if (i % every === 0 || i === labels.length - 1) {
      root.append(svg('text', { x: bx + barW / 2, y: H - 6, class: 'axis', 'text-anchor': 'middle' }, labels[i].slice(5).replace('-', '.')));
    }
  });

  return wrapper;
}

/** Žiedinė diagrama su legenda. items: [{ label, value, cls }] */
export function donut({ items, centerLabel, centerValue }) {
  const total = items.reduce((sum, item) => sum + item.value, 0);
  const root = svg('svg', { viewBox: '0 0 42 42', class: 'donut-svg', role: 'img', 'aria-label': 'Žiedinė diagrama' },
    svg('circle', { cx: 21, cy: 21, r: 15.9155, class: 'donut-track', fill: 'none', 'stroke-width': 4.5 }));

  let offset = 0;
  const segments = [];
  for (const item of items) {
    if (item.value <= 0 || total === 0) continue;
    const pct = (item.value / total) * 100;
    const circle = svg('circle', {
      cx: 21, cy: 21, r: 15.9155, fill: 'none', 'stroke-width': 4.5, pathLength: 100,
      class: `donut-seg ${item.cls}`,
      'stroke-dasharray': '0 100',
      'stroke-dashoffset': -offset,
      transform: 'rotate(-90 21 21)',
    });
    segments.push([circle, Math.max(0, pct - (items.length > 1 ? 0.8 : 0))]);
    root.append(circle);
    offset += pct;
  }

  requestAnimationFrame(() => requestAnimationFrame(() => {
    for (const [circle, pct] of segments) circle.setAttribute('stroke-dasharray', `${pct} ${100 - pct}`);
  }));

  const center = h('div', { class: 'donut-center' },
    h('strong', {}, centerValue ?? formatNumber(total)),
    h('span', {}, centerLabel || 'iš viso'));

  const legend = h('ul', { class: 'legend' }, ...items.map((item) =>
    h('li', {}, h('i', { class: `swatch ${item.cls}`, 'aria-hidden': 'true' }),
      h('span', {}, item.label), h('b', {}, formatNumber(item.value)))));

  return h('div', { class: 'donut' }, h('div', { class: 'donut-ring' }, root, center), legend);
}
