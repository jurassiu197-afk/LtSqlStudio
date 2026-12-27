'use strict';

import { h, api, state, toast, onUnauthorized, isAdmin } from './core.js';
import { startSea, initGlobalFx } from './fx.js';
import { mountAuth } from './auth.js';
import { mountShell } from './shell.js';
import { mountHome } from './home.js';
import { mountWorkspace } from './workspace.js';
import { mountAdmin } from './admin.js';
import { mountHelp } from './help.js';

/* =====================================================================
   Paleidimas ir maršrutizavimas (adresas po #):
     #/login, #/register       – prisijungimas ir registracija
     #/                        – pradžia: klausimai visoms bazėms
     #/db/{vardas}[/tables]    – viena duomenų bazė
     #/admin[/users[/{id}]|/databases|/queries]   – tik administratoriui
     #/as/{id}/...             – administratorius dirba su vartotojo duomenimis
   ===================================================================== */

const app = document.getElementById('app');
let shell = null;
let renderToken = 0;
let firstRender = true;

// ---------- Pagalbinės ----------

function parseHash() {
  const raw = location.hash.replace(/^#/, '') || '/';
  const [pathPart] = raw.split('?');
  const segments = pathPart.split('/').filter(Boolean).map((part) => {
    try { return decodeURIComponent(part); } catch { return part; }
  });
  return segments;
}

export function navigate(path) {
  const target = '#' + path;
  if (location.hash === target) render();
  else location.hash = target;
}

function applyMe(me) {
  state.user = me.user;
  state.limits = { maxDatabases: me.maxDatabases, askPerMinute: me.askPerMinute };
}

async function refreshMe() {
  applyMe(await api('GET', '/api/auth/me'));
}

function setTitle(text) {
  document.title = text ? `${text} – LtSql Studio` : 'LtSql Studio';
}

function showFatal(error) {
  shell = null;
  app.replaceChildren(h('div', { class: 'fatal' },
    h('h1', {}, 'Nepavyko paleisti programos'),
    h('p', {}, error.message),
    h('button', { type: 'button', class: 'btn primary', onclick: () => location.reload() }, 'Bandyti dar kartą')));
}

function showViewError(view, error) {
  view.replaceChildren(h('div', { class: 'empty' },
    h('h2', {}, 'Kažkas nepavyko'),
    h('p', {}, error.message || 'Nežinoma klaida.'),
    h('div', { class: 'actions' },
      h('button', { type: 'button', class: 'btn primary', onclick: () => render() }, 'Bandyti dar kartą'))));
}

// ---------- Prisijungimas ----------

function showAuth(segments) {
  shell = null;
  state.as = null;
  state.asName = '';
  setTitle(segments[0] === 'register' || !state.hasUsers ? 'Registracija' : 'Prisijungimas');

  const mode = segments[0] === 'register' || !state.hasUsers ? 'register' : 'login';
  document.body.dataset.screen = 'auth';

  mountAuth(app, {
    mode,
    onAuthenticated: async () => {
      try { await refreshMe(); } catch { /* limitai lieka numatytieji */ }
      navigate('/');
    },
  });
}

async function logout() {
  try { await api('POST', '/api/auth/logout'); } catch { /* vis tiek atjungiame naršyklėje */ }
  state.user = null;
  state.as = null;
  state.asName = '';
  navigate('/login');
}

let sessionNoticeShown = false;
onUnauthorized(() => {
  if (!state.user || sessionNoticeShown) return;
  sessionNoticeShown = true;
  state.user = null;
  state.as = null;
  render();
  toast('Sesija baigėsi. Prisijunkite iš naujo.', 'error');
  setTimeout(() => { sessionNoticeShown = false; }, 1500);
});

// ---------- Maršrutizatorius ----------

async function render() {
  const token = ++renderToken;
  let segments = parseHash();

  if (!state.user) {
    showAuth(segments);
    firstRender = false;
    return;
  }

  if (segments[0] === 'login' || segments[0] === 'register') {
    navigate('/');
    return;
  }

  document.body.dataset.screen = 'app';

  // Administratorius dirba su kito vartotojo duomenimis: #/as/{id}/...
  if (segments[0] === 'as') {
    const targetId = Number(segments[1]);
    if (!isAdmin() || !Number.isInteger(targetId)) { navigate('/'); return; }

    segments = segments.slice(2);
    if (state.as !== targetId || !state.asName) {
      state.as = targetId;
      state.asName = '';
      try {
        const detail = await api('GET', `/api/admin/users/${targetId}`);
        if (token !== renderToken) return;
        state.asName = detail.user.username;
      } catch {
        state.as = null;
        navigate('/admin/users');
        return;
      }
    }
  } else {
    state.as = null;
    state.asName = '';
  }

  if (!shell) shell = mountShell(app, { navigate, onLogout: logout });

  const path = '/' + segments.join('/');
  shell.setActive(path);

  const view = h('div', { class: 'view' });
  shell.outlet.replaceChildren(view);

  if (!firstRender) {
    window.scrollTo(0, 0);
    shell.outlet.focus({ preventScroll: true });
  }
  firstRender = false;

  try {
    if (segments.length === 0) {
      setTitle('Pradžia');
      await mountHome(view);
    } else if (segments[0] === 'db' && segments[1]) {
      setTitle(segments[1]);
      await mountWorkspace(view, { name: segments[1], tab: segments[2], navigate });
    } else if (segments[0] === 'help') {
      setTitle('Kaip naudotis');
      await mountHelp(view);
    } else if (segments[0] === 'admin') {
      if (!isAdmin()) {
        toast('Šis puslapis skirtas tik administratoriams.', 'error');
        navigate('/');
        return;
      }
      setTitle('Administravimas');
      await mountAdmin(view, { parts: segments.slice(1), navigate });
    } else {
      setTitle('Puslapio nėra');
      view.replaceChildren(h('div', { class: 'empty' },
        h('h2', {}, 'Tokio puslapio nėra'),
        h('div', { class: 'actions' }, h('a', { class: 'btn primary', href: '#/' }, 'Į pradžią'))));
    }
  } catch (e) {
    if (token === renderToken) showViewError(view, e);
  }
}

// ---------- Paleidimas ----------

async function boot() {
  const sea = document.getElementById('sea');
  if (sea) startSea(sea);
  initGlobalFx();

  try {
    const [status, me] = await Promise.all([api('GET', '/api/auth/status'), api('GET', '/api/auth/me')]);
    state.hasUsers = status.hasUsers;
    applyMe(me);
  } catch (e) {
    showFatal(e);
    return;
  }

  window.addEventListener('hashchange', render);
  await render();
}

boot();
