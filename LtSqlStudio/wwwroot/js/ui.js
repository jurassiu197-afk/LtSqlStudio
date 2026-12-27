'use strict';

import { h, svg, toggleTheme, currentTheme, initials } from './core.js';

/* =====================================================================
   Bendri sąsajos elementai: piktogramos, logotipas, temos mygtukas,
   avataras ir duomenų bazės „sluoksnių“ iliustracija.
   ===================================================================== */

const ICONS = {
  sun: ['circle:12,12,4', 'M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6L7 7M17 17l1.4 1.4M5.6 18.4L7 17M17 7l1.4-1.4'],
  moon: ['M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z'],
  eye: ['M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z', 'circle:12,12,3'],
  'eye-off': ['M3 3l18 18', 'M10.6 6.2A10 10 0 0 1 12 6c6.4 0 10 6 10 6a17 17 0 0 1-3.2 3.9', 'M6.6 7.6C3.6 9.5 2 12 2 12s3.6 6 10 6a9.7 9.7 0 0 0 4.2-.9', 'M9.9 9.9a3 3 0 0 0 4.2 4.2'],
  plus: ['M12 5v14M5 12h14'],
  trash: ['M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3'],
  user: ['circle:12,8,4', 'M4 21a8 8 0 0 1 16 0'],
  shield: ['M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z'],
  logout: ['M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3', 'M10 8l-4 4 4 4M6 12h10'],
  key: ['circle:8,15,4', 'M11 12l9-9M16 7l3 3'],
  search: ['circle:11,11,7', 'M20 20l-3.5-3.5'],
  x: ['M6 6l12 12M18 6L6 18'],
  check: ['M5 12.5l4.5 4.5L19 7'],
  chevron: ['M6 9l6 6 6-6'],
  back: ['M19 12H5M11 6l-6 6 6 6'],
  open: ['M14 4h6v6M20 4l-9 9', 'M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5'],
  layers: ['M12 3l9 4.5-9 4.5L3 7.5 12 3z', 'M3 12l9 4.5 9-4.5', 'M3 16.5L12 21l9-4.5'],
  spark: ['M12 3l1.8 5.2L19 10l-5.2 1.8L12 17l-1.8-5.2L5 10l5.2-1.8z', 'M19 16l.7 2 2 .7-2 .7-.7 2-.7-2-2-.7 2-.7z'],
  table: ['M4 5h16v14H4z', 'M4 10h16M4 15h16M10 5v14'],
  edit: ['M4 20h4L19 9l-4-4L4 16v4z', 'M13.5 6.5l4 4'],
  mic: ['M12 3a3 3 0 0 0-3 3v6a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3z', 'M5 11a7 7 0 0 0 14 0M12 18v3M9 21h6'],
  filter: ['M4 5h16l-6.5 8v5.5L10.5 20v-7z'],
  help: ['circle:12,12,9', 'M9.6 9.4a2.5 2.5 0 1 1 3.6 2.2c-.8.4-1.2 1-1.2 1.9', 'M12 17h.01'],
  sort: ['M7 4v16M7 20l-3-3M7 20l3-3', 'M17 20V4M17 4l-3 3M17 4l3 3'],
  send: ['M4 12l16-8-5.5 16-3-6.5z', 'M11.5 13.5L20 4'],
};

export function icon(name, size = 18) {
  const parts = (ICONS[name] || []).map((part) => {
    if (part.startsWith('circle:')) {
      const [cx, cy, r] = part.slice(7).split(',');
      return svg('circle', { cx, cy, r });
    }
    return svg('path', { d: part });
  });

  return svg('svg', {
    viewBox: '0 0 24 24', width: size, height: size, fill: 'none', stroke: 'currentColor',
    'stroke-width': 1.8, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true', class: 'icon',
  }, ...parts);
}

/** Logotipas: jūros banga virš gintaro sluoksnio. */
export function logo(size = 30) {
  const id = 'lg' + Math.random().toString(36).slice(2, 7);
  return svg('svg', { viewBox: '0 0 64 64', width: size, height: size, class: 'logo', 'aria-hidden': 'true' },
    svg('defs', {},
      svg('linearGradient', { id, x1: 0, y1: 0, x2: 0, y2: 1 },
        svg('stop', { offset: 0, 'stop-color': '#ffc95e' }),
        svg('stop', { offset: 1, 'stop-color': '#e4891b' }))),
    svg('rect', { width: 64, height: 64, rx: 18, class: 'logo-bg' }),
    svg('path', { class: 'logo-wave', d: 'M10 26c7-5 11-5 18 0s11 5 18 0 8-3 8-3v8c-7 6-11 6-18 1s-11-5-18 0-8 3-8 3z' }),
    svg('path', { d: 'M10 36c7-4 11-4 18 0s11 4 18 0 8-2 8-2v9c0 6-5 10-12 10H22c-7 0-12-4-12-10z', fill: `url(#${id})` }),
    svg('circle', { cx: 24, cy: 44, r: 1.8, fill: '#fff', 'fill-opacity': 0.55 }),
    svg('circle', { cx: 38, cy: 47, r: 1.4, fill: '#fff', 'fill-opacity': 0.45 }));
}

export function themeButton() {
  const button = h('button', { type: 'button', class: 'icon-btn', title: 'Keisti temą' });
  const paint = () => {
    const light = currentTheme() === 'light';
    button.replaceChildren(icon(light ? 'moon' : 'sun', 18));
    button.setAttribute('aria-label', light ? 'Įjungti tamsią temą' : 'Įjungti šviesią temą');
  };
  button.addEventListener('click', () => { toggleTheme(); paint(); });
  paint();
  return button;
}

export function avatar(name, size = 'md') {
  return h('span', { class: `avatar ${size}`, 'aria-hidden': 'true' }, initials(name));
}

export const badge = (text, cls = '') => h('span', { class: `badge ${cls}` }, text);

function hash(text) {
  let value = 2166136261;
  for (const ch of text) value = Math.imul(value ^ ch.charCodeAt(0), 16777619) >>> 0;
  return value;
}

/**
 * Duomenų bazės „pjūvis“: viršuje jūros banga, žemiau kiekviena lentelė yra gintaro sluoksnis,
 * kurio storis priklauso nuo įrašų skaičiaus, o taškai sluoksnyje – įrašai.
 */
export function strata(db) {
  const W = 220;
  const H = 128;
  const root = svg('svg', { viewBox: `0 0 ${W} ${H}`, class: 'strata', role: 'img',
    'aria-label': `${db.name}: ${db.tableCount} lent., ${db.rowCount} įrašų` });

  const waterTop = 14;
  root.append(svg('path', {
    class: 'strata-water',
    d: `M0 ${waterTop + 6} Q27 ${waterTop - 4} 55 ${waterTop + 6} T110 ${waterTop + 6} T165 ${waterTop + 6} T220 ${waterTop + 6} V${waterTop + 20} H0 Z`,
  }));

  const tables = (db.tableRows || []).slice(0, 7);
  if (tables.length === 0) {
    root.append(svg('rect', { x: 14, y: 44, width: W - 28, height: 66, rx: 10, class: 'strata-empty' }),
      svg('text', { x: W / 2, y: 82, 'text-anchor': 'middle', class: 'strata-empty-text' }, 'tuščia'));
    return root;
  }

  const weights = tables.map((rows) => 1 + Math.log10(rows + 1) * 1.4);
  const total = weights.reduce((a, b) => a + b, 0);
  const top = waterTop + 12;
  const bottom = H - 8;
  const gap = 2;
  const usable = bottom - top - gap * (tables.length - 1);
  const seed = hash(db.name);

  let y = top;
  tables.forEach((rows, i) => {
    const bandH = Math.max(9, (weights[i] / total) * usable);
    const lift = ((seed >> (i * 3)) & 7) - 3;
    root.append(svg('path', {
      class: `strata-band b${i % 5}`,
      d: `M0 ${y + lift * 0.4} Q${W * 0.3} ${y - lift} ${W * 0.55} ${y + lift * 0.5} T${W} ${y - lift * 0.3} V${y + bandH} H0 Z`,
    }));

    const dotCount = Math.min(9, Math.ceil(Math.log10(rows + 1) * 3) + (rows > 0 ? 1 : 0));
    for (let d = 0; d < dotCount; d++) {
      const r1 = hash(`${db.name}${i}${d}`);
      root.append(svg('circle', {
        cx: 14 + (r1 % (W - 28)),
        cy: y + 4 + ((r1 >> 8) % Math.max(2, Math.round(bandH - 7))),
        r: 1.1 + ((r1 >> 16) % 10) / 9,
        class: 'strata-dot',
        style: { animationDelay: `${(r1 >> 4) % 1800}ms` },
      }));
    }

    y += bandH + gap;
  });

  return root;
}
