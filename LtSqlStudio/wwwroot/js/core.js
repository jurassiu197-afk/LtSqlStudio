'use strict';

/* =====================================================================
   Bendri pagalbininkai: elementų kūrimas, serverio užklausos, būsena,
   pranešimai ir dialogai. Visi tekstai dedami per textContent, todėl
   HTML įterpimas (XSS) neįmanomas.
   ===================================================================== */

export const $ = (selector, root = document) => root.querySelector(selector);

/** Trumpas elementų kūrimas: h('div', { class: 'x', onclick: fn }, vaikai...) */
export function h(tag, props, ...children) {
  const node = document.createElement(tag);
  let value;
  let hasValue = false;

  for (const [key, val] of Object.entries(props || {})) {
    if (val === undefined || val === null || val === false) continue;
    if (key === 'class') node.className = val;
    else if (key === 'value') { value = val; hasValue = true; }
    else if (key === 'style' && typeof val === 'object') Object.assign(node.style, val);
    else if (key.startsWith('on') && typeof val === 'function') node.addEventListener(key.slice(2), val);
    else node.setAttribute(key, val === true ? '' : String(val));
  }

  appendAll(node, children);

  // value nustatomas po vaikų, kad <select> rastų savo <option>
  if (hasValue) node.value = value;
  return node;
}

/** SVG elementų kūrimas. */
export function svg(tag, props, ...children) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [key, val] of Object.entries(props || {})) {
    if (val === undefined || val === null || val === false) continue;
    if (key === 'class') node.setAttribute('class', val);
    else if (key === 'style' && typeof val === 'object') Object.assign(node.style, val);
    else if (key.startsWith('on') && typeof val === 'function') node.addEventListener(key.slice(2), val);
    else node.setAttribute(key, String(val));
  }
  appendAll(node, children);
  return node;
}

function appendAll(node, children) {
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    node.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
}

export const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

export const prefersReducedMotion = () =>
  window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

// ---------- Tekstų formatavimas ----------

/** Lietuviški daugiskaitos linksniai: [1 įrašas, 2 įrašai, 10 įrašų]. */
export function plural(n, [one, few, many]) {
  const mod10 = n % 10;
  const mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return `${formatNumber(n)} ${one}`;
  if (mod10 >= 2 && mod10 <= 9 && !(mod100 >= 11 && mod100 <= 19)) return `${formatNumber(n)} ${few}`;
  return `${formatNumber(n)} ${many}`;
}

const numberFormat = new Intl.NumberFormat('lt-LT');
export const formatNumber = (n) => numberFormat.format(n);

export const recordsText = (n) => plural(n, ['įrašas', 'įrašai', 'įrašų']);
export const tablesText = (n) => plural(n, ['lentelė', 'lentelės', 'lentelių']);
export const databasesText = (n) => plural(n, ['duomenų bazė', 'duomenų bazės', 'duomenų bazių']);
export const usersText = (n) => plural(n, ['vartotojas', 'vartotojai', 'vartotojų']);

export function formatSize(bytes) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1).replace('.', ',')} MB`;
}

const relative = new Intl.RelativeTimeFormat('lt', { numeric: 'auto' });

/** „prieš 5 min.“, „vakar“ ir pan. */
export function timeAgo(value) {
  if (!value) return 'niekada';
  const date = new Date(value);
  const seconds = Math.round((date.getTime() - Date.now()) / 1000);
  const abs = Math.abs(seconds);
  if (abs < 45) return 'ką tik';
  if (abs < 3600) return relative.format(Math.round(seconds / 60), 'minute');
  if (abs < 86400) return relative.format(Math.round(seconds / 3600), 'hour');
  if (abs < 86400 * 30) return relative.format(Math.round(seconds / 86400), 'day');
  return date.toLocaleDateString('lt-LT');
}

export const formatDate = (value) =>
  value ? new Date(value).toLocaleDateString('lt-LT', { year: 'numeric', month: '2-digit', day: '2-digit' }) : '';

export const formatDateTime = (value) =>
  value ? new Date(value).toLocaleString('lt-LT', { dateStyle: 'short', timeStyle: 'short' }) : '';

export const TYPES = [
  ['TEXT', 'Tekstas'],
  ['INTEGER', 'Sveikasis skaičius'],
  ['REAL', 'Skaičius su kableliu'],
  ['DATE', 'Data'],
  ['BOOLEAN', 'Taip / ne'],
];

export function typeLabel(column) {
  if (column.isPrimaryKey) return 'numeris';
  const found = TYPES.find(([value]) => value === column.type.toUpperCase());
  return found ? found[1].toLowerCase() : column.type.toLowerCase();
}

export const isNumericType = (type) => ['INTEGER', 'REAL'].includes(String(type).toUpperCase());

export function formatCell(value, type) {
  if (value === null || value === undefined) return h('span', { class: 'null' }, 'tuščia');
  if (String(type).toUpperCase() === 'BOOLEAN') {
    if (value === 1 || value === '1' || value === true) return 'taip';
    if (value === 0 || value === '0' || value === false) return 'ne';
  }
  if (typeof value === 'number') return String(value).replace('.', ',');
  return String(value);
}

// ---------- Būsena ----------

export const state = {
  user: null,                                   // prisijungęs vartotojas
  as: null,                                     // administratorius dirba su šio vartotojo duomenimis
  asName: '',
  limits: { maxDatabases: 10, askPerMinute: 10 },
  hasUsers: true,
};

export const isAdmin = () => !!state.user && state.user.role === 'admin';

// ---------- Serverio užklausos ----------

export class ApiError extends Error {
  constructor(message, status, fields) {
    super(message);
    this.status = status;
    this.fields = fields || null;
  }
}

let unauthorizedHandler = () => {};
export const onUnauthorized = (fn) => { unauthorizedHandler = fn; };

export async function api(method, url, body) {
  // Administratoriaus „dirbu kaip vartotojas“ režimas: visos bazių užklausos pereina per ?as=
  if (state.as && url.startsWith('/api/') && !url.startsWith('/api/auth') && !url.startsWith('/api/admin')) {
    url += (url.includes('?') ? '&' : '?') + 'as=' + encodeURIComponent(state.as);
  }

  const headers = { 'X-Requested-With': 'ltsql' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';

  let response;
  try {
    response = await fetch(url, {
      method,
      headers,
      credentials: 'same-origin',
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });
  } catch {
    throw new ApiError('Nepavyko pasiekti serverio. Patikrinkite, ar programa paleista.', 0);
  }

  if (response.status === 204) return null;

  let data = null;
  try { data = await response.json(); } catch { /* tuščias arba ne JSON atsakymas */ }

  if (!response.ok) {
    const isLoginCall = url.startsWith('/api/auth/login') || url.startsWith('/api/auth/register');
    if (response.status === 401 && !isLoginCall) unauthorizedHandler();
    throw new ApiError((data && data.error) || `Serverio klaida (${response.status}).`, response.status, data && data.fields);
  }
  return data;
}

export const dbUrl = (db) => `/api/databases/${encodeURIComponent(db)}`;
export const tableUrl = (db, table) => `${dbUrl(db)}/tables/${encodeURIComponent(table)}`;

/** Paleidžia veiksmą ir klaidą parodo pranešimu. */
export async function run(action) {
  try {
    return await action();
  } catch (e) {
    toast(e.message, 'error');
    return undefined;
  }
}

// ---------- Pranešimai ----------

export function toast(message, kind = 'ok') {
  const box = $('#toasts');
  const el = h('div', { class: 'toast ' + kind, role: kind === 'error' ? 'alert' : 'status' },
    h('span', { class: 'toast-dot', 'aria-hidden': 'true' }),
    h('span', { class: 'toast-text' }, message));
  box.append(el);

  const close = () => {
    el.classList.add('leaving');
    setTimeout(() => el.remove(), 220);
  };
  el.addEventListener('click', close);
  setTimeout(close, kind === 'error' ? 7000 : 3600);

  while (box.children.length > 4) box.firstElementChild.remove();
}

// ---------- Dialogai ----------

/**
 * Atidaro dialogą. onSubmit gali mesti klaidą – ji parodoma dialoge, o jis lieka atidarytas
 * (ValidationException laukų klaidos perduodamos per onFieldErrors).
 * Grąžina true, jei vartotojas patvirtino ir onSubmit pavyko.
 */
export function openDialog({ title, body, okLabel = 'Gerai', danger = false, onSubmit, canSubmit, wide = false }) {
  const dlg = $('#dlg');
  const form = $('#dlgForm');
  const ok = $('#dlgOk');
  const error = $('#dlgError');

  return new Promise((resolve) => {
    $('#dlgTitle').textContent = title;
    $('#dlgBody').replaceChildren(...(Array.isArray(body) ? body : [body]).filter((node) => node !== null && node !== undefined && node !== false));
    dlg.classList.toggle('wide', wide);

    ok.textContent = okLabel;
    ok.className = 'btn ' + (danger ? 'danger' : 'primary');
    ok.disabled = false;
    error.textContent = '';
    error.hidden = true;

    // Pvz., ištrynimo patvirtinimas: mygtukas aktyvus tik tada, kai įvestas reikiamas tekstas.
    const refresh = () => { if (canSubmit) ok.disabled = !canSubmit(); };
    form.oninput = refresh;
    refresh();

    let busy = false;
    form.onsubmit = async (event) => {
      event.preventDefault();
      if (busy || (canSubmit && !canSubmit())) return;
      busy = true;
      ok.disabled = true;
      try {
        if (onSubmit) await onSubmit();
        dlg.close('ok');
      } catch (e) {
        error.textContent = e.message;
        error.hidden = false;
      } finally {
        busy = false;
        refresh();
        if (!canSubmit) ok.disabled = false;
      }
    };

    $('#dlgCancel').onclick = () => dlg.close('cancel');
    dlg.onclose = () => {
      form.oninput = null;
      resolve(dlg.returnValue === 'ok');
    };

    dlg.returnValue = '';
    dlg.showModal();

    const first = dlg.querySelector('input, select, textarea');
    if (first) first.focus();
  });
}

export function confirmAction({ title, message, okLabel, onConfirm }) {
  return openDialog({ title, body: h('p', {}, message), okLabel, danger: true, onSubmit: onConfirm });
}

/** Pavojingam veiksmui: reikia įrašyti nurodytą tekstą (pvz., vartotojo vardą). */
export function typedConfirm({ title, message, phrase, okLabel, onConfirm }) {
  const input = h('input', { type: 'text', autocomplete: 'off', spellcheck: 'false', 'aria-label': `Įrašykite ${phrase}` });
  return openDialog({
    title,
    okLabel,
    danger: true,
    body: [
      h('p', {}, message),
      field(`Patvirtinimui įrašykite „${phrase}“`, input),
    ],
    canSubmit: () => input.value.trim().toLowerCase() === phrase.toLowerCase(),
    onSubmit: onConfirm,
  });
}

export const field = (label, control, hint) =>
  h('label', { class: 'field' }, h('span', { class: 'field-label' }, label), control,
    hint ? h('span', { class: 'hint' }, hint) : null);

export const typeSelect = (selected = 'TEXT') =>
  h('select', { 'aria-label': 'Stulpelio tipas', value: selected },
    ...TYPES.map(([value, label]) => h('option', { value }, label)));

// ---------- Tema ----------

export function currentTheme() {
  return document.documentElement.dataset.theme === 'light' ? 'light' : 'dark';
}

export function toggleTheme() {
  const next = currentTheme() === 'light' ? 'dark' : 'light';
  document.documentElement.dataset.theme = next;
  try { localStorage.setItem('ltsql.theme', next); } catch { /* privatus langas */ }
  window.dispatchEvent(new CustomEvent('themechange', { detail: next }));
  return next;
}

// ---------- SQL paryškinimas (be innerHTML) ----------

const SQL_KEYWORDS = new Set((
  'SELECT FROM WHERE JOIN LEFT RIGHT INNER OUTER CROSS ON GROUP BY ORDER HAVING LIMIT OFFSET AS AND OR NOT IN IS NULL LIKE ' +
  'BETWEEN DISTINCT ASC DESC UNION ALL WITH CASE WHEN THEN ELSE END EXISTS'
).split(' '));

const SQL_TOKEN = /('(?:[^'\\]|\\.|'')*'?)|(`[^`]*`?)|(\b\d+(?:\.\d+)?\b)|([A-Za-z_][A-Za-z0-9_]*)|(\s+)|(.)/gs;

/** Grąžina elementų fragmentą su paryškinta SQL sintakse. */
export function highlightSql(text) {
  const frag = document.createDocumentFragment();
  for (const m of text.matchAll(SQL_TOKEN)) {
    const [token, str, quoted, num, word] = m;
    if (str) frag.append(h('span', { class: 'sql-s' }, token));
    else if (quoted) frag.append(h('span', { class: 'sql-q' }, token));
    else if (num) frag.append(h('span', { class: 'sql-n' }, token));
    else if (word && SQL_KEYWORDS.has(word.toUpperCase())) frag.append(h('span', { class: 'sql-k' }, token));
    else if (word && /^[A-Za-z_]+$/.test(word) && text[m.index + token.length] === '(') frag.append(h('span', { class: 'sql-f' }, token));
    else frag.append(document.createTextNode(token));
  }
  return frag;
}

export function debounce(fn, ms) {
  let timer = 0;
  return (...args) => {
    clearTimeout(timer);
    timer = setTimeout(() => fn(...args), ms);
  };
}

export const initials = (name) => (name || '?').trim().slice(0, 1).toUpperCase();

/** Nuoroda į puslapį; administratoriaus „dirbu kaip vartotojas“ režime išsaugo /as/ID priešdėlį. */
export const link = (path) => '#' + (state.as ? `/as/${state.as}` : '') + path;

export const dbLink = (name, tab) => link(`/db/${encodeURIComponent(name)}${tab ? '/' + tab : ''}`);
