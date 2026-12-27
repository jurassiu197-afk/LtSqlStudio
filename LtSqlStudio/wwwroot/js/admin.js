'use strict';

import {
  h, api, state, toast, run, typedConfirm, openDialog, debounce,
  formatNumber, formatSize, formatDate, formatDateTime, timeAgo,
  databasesText, tablesText, recordsText, usersText,
} from './core.js';
import { icon, avatar, badge } from './ui.js';
import { countUp, spotlight } from './fx.js';
import { lineChart, barChart, donut } from './charts.js';
import { statusText } from './query.js';
import { textField, passwordMeter } from './auth.js';
import { rules, LIMITS } from './rules.js';

/* =====================================================================
   Administratoriaus puslapiai: apžvalga, vartotojai, visos duomenų bazės
   ir užklausų žurnalas. Serveris tikrina rolę kiekvienoje užklausoje –
   čia tik sąsaja.
   ===================================================================== */

const SECTIONS = [
  { path: '', label: 'Apžvalga', icon: 'layers' },
  { path: 'users', label: 'Vartotojai', icon: 'user' },
  { path: 'databases', label: 'Duomenų bazės', icon: 'table' },
  { path: 'queries', label: 'Užklausos', icon: 'spark' },
];

const STATUS_CLASS = {
  ok: 'c-tide', repaired: 'c-sand', error: 'c-coral', refused: 'c-slate', api_error: 'c-amber',
  applied: 'c-tide', proposed: 'c-sand', cancelled: 'c-slate',
};

const loading = () => h('p', { class: 'loading-line' }, 'Kraunama…');

export async function mountAdmin(view, { parts, navigate }) {
  view.classList.add('admin');
  const [section = '', id] = parts;
  const known = SECTIONS.some((s) => s.path === section);

  const body = h('div', { class: 'admin-body' }, loading());

  view.replaceChildren(
    h('header', { class: 'admin-head' },
      h('div', {},
        h('h1', {}, 'Administravimas'),
        h('p', { class: 'lead' }, 'Visi vartotojai, jų duomenų bazės ir užklausos vienoje vietoje.')),
      h('nav', { class: 'subnav', 'aria-label': 'Administravimo skiltys' }, ...SECTIONS.map((s) =>
        h('a', {
          href: '#/admin' + (s.path ? '/' + s.path : ''), class: 'subnav-link',
          'aria-current': s.path === (known ? section : '') ? 'page' : null,
        }, icon(s.icon, 16), s.label)))),
    body);

  if (!known) { notFound(body); return; }

  if (section === 'users' && id !== undefined) {
    const userId = Number(id);
    if (!Number.isInteger(userId)) { notFound(body); return; }
    await userDetail(body, userId, navigate);
  } else if (section === 'users') await usersList(body, navigate);
  else if (section === 'databases') await databasesList(body, navigate);
  else if (section === 'queries') await queriesLog(body);
  else await overview(body, navigate);
}

function notFound(body) {
  body.replaceChildren(h('div', { class: 'empty' },
    h('h2', {}, 'Tokio puslapio nėra'),
    h('div', { class: 'actions' }, h('a', { class: 'btn primary', href: '#/admin' }, 'Į apžvalgą'))));
}

// ---------- Bendri elementai ----------

function dataTable(headers, rows, { caption, className = '' } = {}) {
  return h('div', { class: 'table-wrap', tabindex: '0', role: 'region', 'aria-label': caption || 'Lentelė' },
    h('table', { class: `grid admin-grid ${className}` },
      h('thead', {}, h('tr', {}, ...headers.map((cell) =>
        h('th', { class: cell.num ? 'num' : '', scope: 'col' }, cell.label ?? cell)))),
      h('tbody', {}, ...rows)));
}

const cell = (content, num = false) => h('td', { class: num ? 'num' : '' }, content);

function userCell(user) {
  return h('div', { class: 'user-cell' },
    avatar(user.username),
    h('div', {}, h('strong', {}, user.username), h('span', {}, user.email)));
}

function roleBadge(role) {
  return role === 'admin' ? badge('Administratorius', 'admin') : badge('Vartotojas');
}

function stateBadge(active) {
  return active ? badge('Aktyvus', 'ok') : badge('Išjungtas', 'off');
}

function startWorkingAs(user, path, navigate) {
  state.as = user.id;
  state.asName = user.username;
  navigate(`/as/${user.id}${path}`);
}

function deleteDatabaseFor(ownerId, name, after) {
  return typedConfirm({
    title: 'Ištrinti vartotojo duomenų bazę?',
    message: `Bazė „${name}“ ir visi jos duomenys bus ištrinti negrįžtamai.`,
    phrase: name,
    okLabel: 'Ištrinti bazę',
    // ?as= nurodo, kurio vartotojo bazę trina administratorius
    onConfirm: () => api('DELETE', `/api/databases/${encodeURIComponent(name)}?as=${ownerId}`),
  }).then((deleted) => {
    if (deleted) { toast(`Duomenų bazė „${name}“ ištrinta.`); after(); }
    return deleted;
  });
}

function queryTable(items, { showUser = true } = {}) {
  if (items.length === 0) return h('p', { class: 'empty-line' }, 'Užklausų pagal šiuos kriterijus nėra.');

  const headers = ['Laikas', ...(showUser ? ['Vartotojas'] : []), 'Bazė', 'Klausimas', 'Būsena'];
  const rows = items.map((item) => {
    const detail = item.sql
      ? h('details', { class: 'sql-peek' },
        h('summary', {}, item.question),
        h('pre', { class: 'sql-view' }, h('code', {}, item.sql)),
        item.explanation ? h('p', { class: 'gloss-note' }, item.explanation) : null)
      : h('span', {}, item.question);

    return h('tr', {},
      h('td', { class: 'nowrap', title: formatDateTime(item.createdAt) }, timeAgo(item.createdAt)),
      showUser ? h('td', {}, item.username || `#${item.userId ?? '?'}`) : null,
      h('td', {}, item.db === '*' ? 'visos' : item.db),
      h('td', { class: 'wide' }, detail),
      h('td', {}, h('span', { class: 'status-pill' }, h('i', { class: `status-dot ${item.status}`, 'aria-hidden': 'true' }), statusText(item.status))));
  });

  return dataTable(headers, rows, { caption: 'Užklausų žurnalas' });
}

// ---------- Apžvalga ----------

async function overview(body) {
  const data = await api('GET', '/api/admin/overview');
  const { users, databases, queries } = data;

  const successRate = queries.total > 0 ? Math.round((queries.ok / queries.total) * 100) : 0;

  function tile({ label, value, note, format = (n) => formatNumber(Math.round(n)), icon: iconName }) {
    const number = h('strong', { class: 'tile-value' }, '0');
    countUp(number, value, { format });
    return spotlight(h('div', { class: 'tile' },
      h('span', { class: 'tile-icon', 'aria-hidden': 'true' }, icon(iconName, 18)),
      h('span', { class: 'tile-label' }, label),
      number,
      h('span', { class: 'tile-note' }, note)));
  }

  const tiles = h('div', { class: 'tiles' },
    tile({
      label: 'Vartotojai', value: users.total, icon: 'user',
      note: `${users.active} aktyvių, ${users.admins} admin., +${users.new7d} per 7 dienas`,
    }),
    tile({
      label: 'Duomenų bazės', value: databases.total, icon: 'layers',
      note: `${tablesText(databases.tables)}, ${recordsText(databases.rows)}, ${formatSize(databases.sizeBytes)}`,
    }),
    tile({
      label: 'Užklausos', value: queries.total, icon: 'spark',
      note: `${formatNumber(queries.last24h)} per pastarąsias 24 val.`,
    }),
    tile({
      label: 'Sėkmingumas', value: successRate, icon: 'check',
      format: (n) => `${Math.round(n)} %`,
      note: `vidutinis atsakymo laikas ${formatNumber(Math.round(queries.avgMs))} ms`,
    }));

  const perDay = data.queriesPerDay;
  const queriesCard = h('section', { class: 'panel wide-panel' },
    h('header', { class: 'panel-head' },
      h('h2', {}, 'Užklausos per 14 dienų'),
      h('ul', { class: 'legend inline' },
        h('li', {}, h('i', { class: 'swatch c-amber', 'aria-hidden': 'true' }), h('span', {}, 'Visos')),
        h('li', {}, h('i', { class: 'swatch c-tide', 'aria-hidden': 'true' }), h('span', {}, 'Sėkmingos')))),
    lineChart({
      labels: perDay.map((d) => d.date),
      series: [
        { name: 'Visos', values: perDay.map((d) => d.count), cls: 'c-amber' },
        { name: 'Sėkmingos', values: perDay.map((d) => d.ok), cls: 'c-tide' },
      ],
      caption: 'Užklausų skaičius per dieną',
    }));

  const statusCard = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' }, h('h2', {}, 'Užklausų rezultatai')),
    data.statuses.length === 0
      ? h('p', { class: 'empty-line' }, 'Kol kas užklausų nėra.')
      : donut({
        items: data.statuses.map((s) => ({ label: statusText(s.status), value: s.count, cls: STATUS_CLASS[s.status] || 'c-slate' })),
        centerLabel: 'užklausų',
      }));

  const signups = data.signupsPerDay;
  const signupsCard = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' }, h('h2', {}, 'Naujos registracijos')),
    barChart({ labels: signups.map((d) => d.date), values: signups.map((d) => d.count), cls: 'c-tide', unit: ' reg.' }));

  const maxQueries = Math.max(1, ...data.topUsers.map((u) => u.queries));
  const topCard = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' }, h('h2', {}, 'Aktyviausi vartotojai')),
    data.topUsers.length === 0
      ? h('p', { class: 'empty-line' }, 'Dar niekas neklausė.')
      : h('ol', { class: 'ranking' }, ...data.topUsers.map((u) =>
        h('li', {},
          h('a', { href: `#/admin/users/${u.userId}` }, u.username),
          h('span', { class: 'rank-bar', 'aria-hidden': 'true' },
            h('i', { style: { width: `${Math.max(4, (u.queries / maxQueries) * 100)}%` } })),
          h('b', {}, formatNumber(u.queries))))));

  const newest = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' },
      h('h2', {}, 'Naujausi vartotojai'),
      h('a', { class: 'btn quiet sm', href: '#/admin/users' }, 'Visi')),
    h('ul', { class: 'people' }, ...data.newestUsers.map((u) =>
      h('li', {},
        h('a', { href: `#/admin/users/${u.id}` }, userCell(u)),
        h('span', { class: 'when' }, timeAgo(u.createdAt))))));

  body.replaceChildren(tiles, h('div', { class: 'panel-grid' }, queriesCard, statusCard, signupsCard, topCard, newest));
}

// ---------- Vartotojų sąrašas ----------

async function usersList(body, navigate) {
  const results = h('div', { class: 'results' }, loading());
  const count = h('span', { class: 'result-count' });

  async function load(query) {
    const rows = await api('GET', `/api/admin/users${query ? `?q=${encodeURIComponent(query)}` : ''}`);
    count.textContent = usersText(rows.length);

    if (rows.length === 0) {
      results.replaceChildren(h('p', { class: 'empty-line' }, query ? `Pagal „${query}“ vartotojų nerasta.` : 'Vartotojų dar nėra.'));
      return;
    }

    const tableRows = rows.map((u) => {
      const tr = h('tr', { class: 'clickable' },
        cell(h('a', { class: 'row-link', href: `#/admin/users/${u.id}` }, userCell(u))),
        cell(roleBadge(u.role)),
        cell(stateBadge(u.isActive)),
        cell(formatNumber(u.databaseCount), true),
        cell(formatNumber(u.queryCount), true),
        cell(h('span', { title: formatDateTime(u.createdAt) }, formatDate(u.createdAt))),
        cell(h('span', { title: u.lastLoginAt ? formatDateTime(u.lastLoginAt) : '' }, timeAgo(u.lastLoginAt))));
      tr.addEventListener('click', (e) => {
        if (!(e.target instanceof Element) || !e.target.closest('a')) navigate(`/admin/users/${u.id}`);
      });
      return tr;
    });

    results.replaceChildren(dataTable(
      ['Vartotojas', 'Rolė', 'Būsena', { label: 'Bazės', num: true }, { label: 'Užklausos', num: true }, 'Registruotas', 'Paskutinis prisijungimas'],
      tableRows, { caption: 'Vartotojai' }));
  }

  const search = h('input', {
    type: 'search', placeholder: 'Ieškoti pagal vardą arba el. paštą', maxlength: '100', autocomplete: 'off',
    'aria-label': 'Ieškoti vartotojų',
  });
  const debounced = debounce((value) => run(() => load(value.trim())), 250);
  search.addEventListener('input', () => debounced(search.value));

  body.replaceChildren(
    h('div', { class: 'toolbar' }, h('label', { class: 'search' }, icon('search', 16), search), count),
    results);
  await load('');
}

// ---------- Vienas vartotojas ----------

async function userDetail(body, userId, navigate) {
  let detail;
  try {
    detail = await api('GET', `/api/admin/users/${userId}`);
  } catch (e) {
    if (e.status !== 404) throw e;
    notFound(body);
    return;
  }

  const { user } = detail;
  const isSelf = user.id === state.user.id;
  const reload = () => mountAdmin(body.closest('.admin'), { parts: ['users', String(userId)], navigate });

  async function update(patch, message) {
    const done = await run(async () => {
      await api('PUT', `/api/admin/users/${userId}`, patch);
      return true;
    });
    if (done) { toast(message); reload(); }
  }

  async function changeRole() {
    const next = user.role === 'admin' ? 'user' : 'admin';
    const ok = await openDialog({
      title: next === 'admin' ? 'Suteikti administratoriaus teises?' : 'Atimti administratoriaus teises?',
      okLabel: next === 'admin' ? 'Suteikti teises' : 'Atimti teises',
      danger: next !== 'admin',
      body: h('p', {}, next === 'admin'
        ? `Vartotojas „${user.username}“ matys visų vartotojų duomenis ir galės juos keisti.`
        : `Vartotojas „${user.username}“ matys tik savo duomenų bazes.`),
      onSubmit: () => api('PUT', `/api/admin/users/${userId}`, { role: next }),
    });
    if (ok) { toast('Rolė pakeista.'); reload(); }
  }

  async function toggleActive() {
    if (user.isActive) {
      const ok = await openDialog({
        title: 'Išjungti paskyrą?',
        okLabel: 'Išjungti',
        danger: true,
        body: h('p', {}, `Vartotojas „${user.username}“ bus atjungtas ir nebegalės prisijungti. Duomenys išliks.`),
        onSubmit: () => api('PUT', `/api/admin/users/${userId}`, { isActive: false }),
      });
      if (ok) { toast('Paskyra išjungta.'); reload(); }
    } else {
      await update({ isActive: true }, 'Paskyra vėl aktyvi.');
    }
  }

  async function setPassword() {
    const next = textField({
      name: 'adminNewPassword', label: 'Naujas slaptažodis', type: 'password', autocomplete: 'new-password',
      maxlength: LIMITS.passwordMax, validate: (v) => rules.password(v, user.username, user.email),
    });
    const meter = passwordMeter(() => next.value);
    next.input.addEventListener('input', () => meter.update());
    next.el.append(meter.el);

    const ok = await openDialog({
      title: `Naujas slaptažodis: ${user.username}`,
      okLabel: 'Nustatyti slaptažodį',
      body: [
        next.el,
        h('p', { class: 'hint' }, 'Vartotojas bus atjungtas visuose įrenginiuose ir turės prisijungti su nauju slaptažodžiu.'),
      ],
      onSubmit: async () => {
        if (!next.check()) throw new Error('Patikrinkite slaptažodį.');
        try {
          await api('POST', `/api/admin/users/${userId}/password`, { newPassword: next.value });
        } catch (e) {
          if (e.fields && e.fields.newPassword) next.setError(e.fields.newPassword);
          throw e;
        }
      },
    });
    if (ok) toast('Slaptažodis pakeistas.');
  }

  async function deleteUser() {
    const ok = await typedConfirm({
      title: 'Ištrinti vartotoją?',
      message: `Paskyra „${user.username}“, jos ${databasesText(detail.databases.length)} ir užklausų istorija bus ištrinti negrįžtamai.`,
      phrase: user.username,
      okLabel: 'Ištrinti vartotoją',
      onConfirm: () => api('DELETE', `/api/admin/users/${userId}`),
    });
    if (ok) { toast(`Vartotojas „${user.username}“ ištrintas.`); navigate('/admin/users'); }
  }

  const successRate = detail.queryCount > 0 ? Math.round((detail.okCount / detail.queryCount) * 100) : 0;

  const head = h('section', { class: 'user-head' },
    avatar(user.username, 'lg'),
    h('div', { class: 'user-head-text' },
      h('h2', {}, user.username, isSelf ? h('span', { class: 'you' }, ' (jūs)') : null),
      h('p', {}, user.email),
      h('div', { class: 'badges' }, roleBadge(user.role), stateBadge(user.isActive)),
      h('p', { class: 'fine' },
        `Registruotas ${formatDate(user.createdAt)}, paskutinį kartą prisijungė ${user.lastLoginAt ? timeAgo(user.lastLoginAt) : 'niekada'}.`)),
    h('div', { class: 'actions stack' },
      h('button', { type: 'button', class: 'btn primary', onclick: () => startWorkingAs(user, '/', navigate) },
        icon('open', 16), 'Dirbti kaip šis vartotojas'),
      h('button', { type: 'button', class: 'btn ghost', onclick: setPassword }, icon('key', 16), 'Nustatyti slaptažodį'),
      h('button', { type: 'button', class: 'btn ghost', onclick: changeRole, disabled: isSelf || undefined,
        title: isSelf ? 'Savo rolės keisti negalima' : undefined },
      icon('shield', 16), user.role === 'admin' ? 'Atimti administratoriaus teises' : 'Padaryti administratoriumi'),
      h('button', { type: 'button', class: 'btn ghost', onclick: toggleActive, disabled: isSelf || undefined,
        title: isSelf ? 'Savo paskyros išjungti negalima' : undefined },
      user.isActive ? 'Išjungti paskyrą' : 'Įjungti paskyrą'),
      h('button', { type: 'button', class: 'btn quiet-danger', onclick: deleteUser, disabled: isSelf || undefined,
        title: isSelf ? 'Savo paskyros ištrinti negalima' : undefined },
      icon('trash', 16), 'Ištrinti vartotoją')));

  const stats = h('div', { class: 'mini-stats' },
    h('div', {}, h('strong', {}, formatNumber(detail.databases.length)), h('span', {}, 'duomenų bazės')),
    h('div', {}, h('strong', {}, formatNumber(detail.queryCount)), h('span', {}, 'užklausos')),
    h('div', {}, h('strong', {}, `${successRate} %`), h('span', {}, 'sėkmingų')));

  const dbRows = detail.databases.map((db) => h('tr', {},
    cell(h('strong', {}, db.name)),
    cell(formatNumber(db.tableCount), true),
    cell(formatNumber(db.rowCount), true),
    cell(formatSize(db.sizeBytes), true),
    cell(h('div', { class: 'row-actions' },
      h('button', { type: 'button', class: 'btn ghost sm', onclick: () => startWorkingAs(user, `/db/${encodeURIComponent(db.name)}/tables`, navigate) }, 'Atidaryti'),
      h('button', { type: 'button', class: 'btn quiet-danger sm', 'aria-label': `Ištrinti bazę ${db.name}`,
        onclick: () => deleteDatabaseFor(userId, db.name, reload) }, icon('trash', 15))))));

  const databasesBlock = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' }, h('h2', {}, 'Duomenų bazės')),
    detail.databases.length === 0
      ? h('p', { class: 'empty-line' }, 'Šis vartotojas dar nesukūrė nė vienos duomenų bazės.')
      : dataTable(['Pavadinimas', { label: 'Lentelės', num: true }, { label: 'Įrašai', num: true }, { label: 'Dydis', num: true }, ''], dbRows, { caption: 'Vartotojo duomenų bazės' }));

  const queriesBlock = h('section', { class: 'panel' },
    h('header', { class: 'panel-head' },
      h('h2', {}, 'Paskutinės užklausos'),
      h('a', { class: 'btn quiet sm', href: `#/admin/queries?user=${userId}` }, 'Visos')),
    queryTable(detail.recentQueries, { showUser: false }));

  body.replaceChildren(
    h('a', { class: 'back', href: '#/admin/users' }, icon('back', 16), 'Visi vartotojai'),
    head, stats, databasesBlock, queriesBlock);
}

// ---------- Visos duomenų bazės ----------

async function databasesList(body, navigate) {
  const rows = await api('GET', '/api/admin/databases');
  const results = h('div', { class: 'results' });
  const count = h('span', { class: 'result-count' });
  const search = h('input', {
    type: 'search', placeholder: 'Ieškoti pagal bazę arba savininką', maxlength: '100', autocomplete: 'off',
    'aria-label': 'Ieškoti duomenų bazių',
  });

  async function reload() {
    const fresh = await api('GET', '/api/admin/databases');
    rows.splice(0, rows.length, ...fresh);
    paint();
  }

  function paint() {
    const query = search.value.trim().toLowerCase();
    const shown = rows.filter((r) => !query || r.name.toLowerCase().includes(query) || r.owner.toLowerCase().includes(query));
    count.textContent = databasesText(shown.length);

    if (shown.length === 0) {
      results.replaceChildren(h('p', { class: 'empty-line' }, rows.length ? 'Pagal paiešką nieko nerasta.' : 'Duomenų bazių dar nėra.'));
      return;
    }

    results.replaceChildren(dataTable(
      ['Duomenų bazė', 'Savininkas', { label: 'Lentelės', num: true }, { label: 'Įrašai', num: true }, { label: 'Dydis', num: true }, ''],
      shown.map((r) => {
        const owner = { id: r.ownerId, username: r.owner };
        return h('tr', {},
          cell(h('strong', {}, r.name)),
          cell(h('a', { href: `#/admin/users/${r.ownerId}` }, r.owner)),
          cell(formatNumber(r.tableCount), true),
          cell(formatNumber(r.rowCount), true),
          cell(formatSize(r.sizeBytes), true),
          cell(h('div', { class: 'row-actions' },
            h('button', { type: 'button', class: 'btn ghost sm', onclick: () => startWorkingAs(owner, `/db/${encodeURIComponent(r.name)}/tables`, navigate) }, 'Atidaryti'),
            h('button', { type: 'button', class: 'btn quiet-danger sm', 'aria-label': `Ištrinti bazę ${r.name}`,
              onclick: () => deleteDatabaseFor(r.ownerId, r.name, () => run(reload)) }, icon('trash', 15)))));
      }),
      { caption: 'Visos duomenų bazės' }));
  }

  search.addEventListener('input', paint);
  body.replaceChildren(
    h('div', { class: 'toolbar' }, h('label', { class: 'search' }, icon('search', 16), search), count),
    results);
  paint();
}

// ---------- Užklausų žurnalas ----------

async function queriesLog(body) {
  const params = new URLSearchParams(location.hash.split('?')[1] || '');
  const filter = { userId: params.get('user') || '', status: '', limit: '100' };

  const users = await api('GET', '/api/admin/users');
  const results = h('div', { class: 'results' }, loading());

  const userSelect = h('select', { 'aria-label': 'Vartotojas' },
    h('option', { value: '' }, 'Visi vartotojai'),
    ...users.map((u) => h('option', { value: String(u.id) }, u.username)));
  userSelect.value = filter.userId;

  const statusSelect = h('select', { 'aria-label': 'Būsena' },
    h('option', { value: '' }, 'Visos būsenos'),
    ...['ok', 'repaired', 'error', 'refused', 'api_error', 'proposed', 'applied', 'cancelled'].map((s) => h('option', { value: s }, statusText(s))));

  const limitSelect = h('select', { 'aria-label': 'Kiek rodyti' },
    ...['50', '100', '200'].map((n) => h('option', { value: n }, `Rodyti ${n}`)));
  limitSelect.value = filter.limit;

  async function load() {
    const query = new URLSearchParams();
    if (userSelect.value) query.set('userId', userSelect.value);
    if (statusSelect.value) query.set('status', statusSelect.value);
    query.set('limit', limitSelect.value);
    results.replaceChildren(queryTable(await api('GET', `/api/admin/queries?${query}`)));
  }

  for (const select of [userSelect, statusSelect, limitSelect]) {
    select.addEventListener('change', () => run(load));
  }

  body.replaceChildren(
    h('div', { class: 'toolbar' }, userSelect, statusSelect, limitSelect),
    results);
  await load();
}
