'use strict';

import { h, svg } from './core.js';
import { icon } from './ui.js';
import { donut } from './charts.js';

/* =====================================================================
   Ataskaitos kortelė: diagrama (stulpelinė, linijinė, skritulinė) arba
   lentelė, atsisiuntimas CSV failu ir spausdinimas (PDF).
   Diagramos piešiamos paprastu SVG / HTML be bibliotekų.
   ===================================================================== */

const fmt = new Intl.NumberFormat('lt-LT', { maximumFractionDigits: 2 });
export const formatValue = (n) => fmt.format(n);

const PALETTE = ['c-tide', 'c-amber', 'c-coral', 'c-sand', 'c-slate', 'c-mint'];

const CHARTS = [
  ['bar', 'Stulpelinė'],
  ['line', 'Linija'],
  ['pie', 'Skritulinė'],
  ['table', 'Lentelė'],
];

// ---------- Failų atsisiuntimas ir spausdinimas ----------

export function downloadCsvFile(columns, rows, filename) {
  const escape = (value) => {
    if (value === null || value === undefined) return '';
    const text = typeof value === 'boolean' ? (value ? 'taip' : 'ne') : String(value);
    return /[",;\n\r]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
  };
  const lines = [columns.map(escape).join(';'), ...rows.map((row) => row.map(escape).join(';'))];
  // BOM, kad Excel teisingai atpažintų lietuviškas raides
  const blob = new Blob(['\uFEFF' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const a = h('a', { href: url, download: filename });
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}

/** Atspausdina nurodytą elementą (naršyklėje galima pasirinkti „Išsaugoti kaip PDF“). */
export function printNode(node) {
  const root = h('div', { id: 'print-root' }, node.cloneNode(true));
  document.body.append(root);
  document.body.classList.add('printing');

  const done = () => {
    document.body.classList.remove('printing');
    root.remove();
    window.removeEventListener('afterprint', done);
  };
  window.addEventListener('afterprint', done);
  window.print();
}

// ---------- Diagramos ----------

const clip = (text, max) => (text.length > max ? text.slice(0, max - 1) + '…' : text);

function emptyChart() {
  return h('p', { class: 'empty-line' }, 'Pagal šias sąlygas duomenų nėra.');
}

/** Vertikalios kolonos: gerai tinka mėnesiams ar metams. */
function columnChart(points, unitLabel) {
  const W = 640;
  const H = 280;
  const pad = { l: 52, r: 12, t: 14, b: points.length > 8 ? 70 : 40 };
  const innerW = W - pad.l - pad.r;
  const innerH = H - pad.t - pad.b;
  const max = niceMax(Math.max(...points.map((p) => p.value), 0));
  const slot = innerW / points.length;
  const barW = Math.min(46, slot * 0.64);
  const rotate = points.length > 8;

  const root = svg('svg', {
    viewBox: `0 0 ${W} ${H}`, class: 'rep-svg', role: 'img', 'aria-label': `Stulpelinė diagrama: ${unitLabel}`,
  });

  for (let i = 0; i <= 4; i++) {
    const v = (max / 4) * i;
    const y = pad.t + innerH - (v / max) * innerH;
    root.append(
      svg('line', { x1: pad.l, x2: W - pad.r, y1: y, y2: y, class: 'rep-grid' }),
      svg('text', { x: pad.l - 8, y: y + 4, class: 'rep-axis', 'text-anchor': 'end' }, formatValue(v)));
  }

  points.forEach((p, i) => {
    const bh = (p.value / max) * innerH;
    const x = pad.l + slot * i + (slot - barW) / 2;
    const bar = svg('rect', {
      x, y: pad.t + innerH - bh, width: barW, height: Math.max(bh, p.value > 0 ? 2 : 0), rx: 4, class: 'rep-bar',
    }, svg('title', {}, `${p.label}: ${formatValue(p.value)}`));
    root.append(bar);

    const lx = x + barW / 2;
    const label = svg('text', {
      x: lx, y: H - pad.b + 16, class: 'rep-axis', 'text-anchor': rotate ? 'end' : 'middle',
      transform: rotate ? `rotate(-40 ${lx} ${H - pad.b + 16})` : null,
    }, clip(p.label, rotate ? 14 : 12));
    root.append(label);
  });

  return h('div', { class: 'rep-chart' }, root);
}

/** Linija su užpildyta sritimi: tinka laiko eilutėms. */
function lineChart(points, unitLabel) {
  const W = 640;
  const H = 280;
  const pad = { l: 52, r: 18, t: 14, b: points.length > 8 ? 70 : 40 };
  const innerW = W - pad.l - pad.r;
  const innerH = H - pad.t - pad.b;
  const max = niceMax(Math.max(...points.map((p) => p.value), 0));
  const stepX = points.length > 1 ? innerW / (points.length - 1) : 0;
  const x = (i) => (points.length > 1 ? pad.l + i * stepX : pad.l + innerW / 2);
  const y = (v) => pad.t + innerH - (v / max) * innerH;
  const rotate = points.length > 8;

  const root = svg('svg', {
    viewBox: `0 0 ${W} ${H}`, class: 'rep-svg', role: 'img', 'aria-label': `Linijinė diagrama: ${unitLabel}`,
  });

  for (let i = 0; i <= 4; i++) {
    const v = (max / 4) * i;
    root.append(
      svg('line', { x1: pad.l, x2: W - pad.r, y1: y(v), y2: y(v), class: 'rep-grid' }),
      svg('text', { x: pad.l - 8, y: y(v) + 4, class: 'rep-axis', 'text-anchor': 'end' }, formatValue(v)));
  }

  const path = points.map((p, i) => `${i === 0 ? 'M' : 'L'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`).join(' ');
  if (points.length > 1) {
    root.append(
      svg('path', { d: `${path} L${x(points.length - 1).toFixed(1)},${pad.t + innerH} L${x(0).toFixed(1)},${pad.t + innerH} Z`, class: 'rep-area' }),
      svg('path', { d: path, class: 'rep-line' }));
  }

  points.forEach((p, i) => {
    root.append(svg('circle', { cx: x(i), cy: y(p.value), r: 4.5, class: 'rep-dot' },
      svg('title', {}, `${p.label}: ${formatValue(p.value)}`)));
    const showLabel = !rotate || i % Math.ceil(points.length / 12) === 0 || i === points.length - 1;
    if (showLabel) {
      root.append(svg('text', {
        x: x(i), y: H - pad.b + 16, class: 'rep-axis', 'text-anchor': rotate ? 'end' : 'middle',
        transform: rotate ? `rotate(-40 ${x(i)} ${H - pad.b + 16})` : null,
      }, clip(p.label, 14)));
    }
  });

  return h('div', { class: 'rep-chart' }, root);
}

function niceMax(value) {
  if (value <= 0) return 4;
  const pow = Math.pow(10, Math.floor(Math.log10(value)));
  const n = value / pow;
  const step = n <= 1 ? 1 : n <= 2 ? 2 : n <= 4 ? 4 : n <= 5 ? 5 : 10;
  return step * pow;
}

/** Skritulinė diagrama: daugiausia 6 dalys, likusios sujungiamos į „Kiti“. */
function pieChart(points, total) {
  const positive = points.filter((p) => p.value > 0);
  if (positive.length === 0) return emptyChart();

  const main = positive.slice(0, 5);
  const rest = positive.slice(5);
  const items = main.map((p, i) => ({ label: p.label, value: p.value, cls: PALETTE[i] }));
  if (rest.length > 0) items.push({ label: 'Kiti', value: rest.reduce((s, p) => s + p.value, 0), cls: PALETTE[5] });

  return h('div', { class: 'rep-chart rep-pie' },
    donut({ items, centerValue: formatValue(total ?? positive.reduce((s, p) => s + p.value, 0)), centerLabel: 'iš viso' }));
}

function valueTable(report) {
  const head = h('thead', {}, h('tr', {},
    h('th', { scope: 'col' }, report.groupLabel || 'Rodiklis'),
    h('th', { class: 'num', scope: 'col' }, report.metricLabel)));

  const body = h('tbody', {}, ...report.points.map((p) =>
    h('tr', {}, h('td', {}, p.label), h('td', { class: 'num' }, formatValue(p.value)))));

  const foot = report.total !== null && report.total !== undefined && report.points.length > 1
    ? h('tfoot', {}, h('tr', {}, h('th', { scope: 'row' }, 'Iš viso'), h('td', { class: 'num' }, formatValue(report.total))))
    : null;

  return h('div', { class: 'table-wrap rep-table', tabindex: '0', role: 'region', 'aria-label': 'Ataskaitos lentelė' },
    h('table', { class: 'grid' }, head, body, foot));
}

// ---------- Kortelė ----------

/**
 * @param {object} report  serverio ReportResult
 * @param {{ onClose?: () => void }} options
 */
export function reportCard(report, { onClose } = {}) {
  const kpi = !report.groupLabel;
  let chart = kpi ? 'table' : (report.chart || 'bar');
  if (!kpi && chart === 'table' && report.points.length > 0) chart = 'table';

  const body = h('div', { class: 'rep-body' });
  const pills = h('div', { class: 'rep-pills', role: 'group', 'aria-label': 'Diagramos rūšis' });

  function paintBody() {
    if (kpi) {
      body.replaceChildren(h('div', { class: 'rep-kpi' },
        h('strong', {}, formatValue(report.points[0]?.value ?? 0)),
        h('span', {}, report.metricLabel)));
      return;
    }

    if (report.points.length === 0) {
      body.replaceChildren(emptyChart());
      return;
    }

    const parts = [];
    if (chart === 'bar') parts.push(columnChart(report.points, report.metricLabel));
    else if (chart === 'line') parts.push(lineChart(report.points, report.metricLabel));
    else if (chart === 'pie') parts.push(pieChart(report.points, report.total));
    if (chart !== 'table') {
      parts.push(h('p', { class: 'rep-axis-note' },
        `Aukštis rodo: ${report.metricLabel.toLowerCase()}. Grupės: ${report.groupLabel}.`));
    }
    parts.push(valueTable(report));
    body.replaceChildren(...parts);
  }

  function paintPills() {
    pills.replaceChildren(...CHARTS.map(([key, label]) =>
      h('button', {
        type: 'button', class: 'pill', 'aria-pressed': String(chart === key),
        onclick: () => { chart = key; paintPills(); paintBody(); },
      }, label)));
  }

  const card = h('section', { class: 'report-card', 'aria-label': `Ataskaita: ${report.title}` },
    h('header', { class: 'rep-head' },
      h('div', {},
        h('h3', {}, report.title),
        h('p', { class: 'hint' }, report.description + '.')),
      onClose ? h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Uždaryti ataskaitą', onclick: onClose }, icon('x', 16)) : null),
    kpi ? null : h('div', { class: 'rep-tools no-print' }, pills,
      h('span', { class: 'spacer' })),
    body,
    h('footer', { class: 'rep-foot no-print' },
      h('button', {
        type: 'button', class: 'btn quiet sm',
        onclick: () => downloadCsvFile(
          [report.groupLabel || 'Rodiklis', report.metricLabel],
          report.points.map((p) => [p.label, p.value]),
          'ataskaita.csv'),
      }, 'Atsisiųsti CSV'),
      h('button', { type: 'button', class: 'btn quiet sm', onclick: () => printNode(card) }, 'Spausdinti / PDF')));

  if (!kpi) paintPills();
  paintBody();
  return card;
}
