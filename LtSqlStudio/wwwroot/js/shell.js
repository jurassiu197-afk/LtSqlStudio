'use strict';

import { h, state, api, toast, isAdmin, openDialog, link } from './core.js';
import { icon, logo, themeButton, avatar, badge } from './ui.js';
import { textField, passwordMeter } from './auth.js';
import { rules, LIMITS } from './rules.js';

/* =====================================================================
   Programos apvalkalas: viršutinė juosta, vartotojo meniu,
   administratoriaus režimo juosta ir slaptažodžio keitimas.
   ===================================================================== */

export function mountShell(app, { navigate, onLogout }) {
  const outlet = h('main', { class: 'outlet', id: 'main', tabindex: '-1' });
  const nav = h('nav', { class: 'main-nav', 'aria-label': 'Pagrindinė navigacija' });
  const banner = h('div', { class: 'as-banner', role: 'status', hidden: true });

  // ---------- Vartotojo meniu ----------

  const menuButton = h('button', {
    type: 'button', class: 'user-btn', 'aria-haspopup': 'menu', 'aria-expanded': 'false',
  });
  const menu = h('div', { class: 'menu', role: 'menu', hidden: true });

  function closeMenu() {
    menu.hidden = true;
    menuButton.setAttribute('aria-expanded', 'false');
  }

  function openMenu() {
    menu.hidden = false;
    menuButton.setAttribute('aria-expanded', 'true');
    const first = menu.querySelector('[role=menuitem]');
    if (first) first.focus();
  }

  menuButton.addEventListener('click', () => (menu.hidden ? openMenu() : closeMenu()));
  document.addEventListener('click', (e) => {
    if (!menu.hidden && !menu.contains(e.target) && !menuButton.contains(e.target)) closeMenu();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && !menu.hidden) { closeMenu(); menuButton.focus(); }
  });

  function paintUser() {
    const user = state.user;
    menuButton.replaceChildren(avatar(user.username), h('span', { class: 'user-name' }, user.username), icon('chevron', 16));
    menu.replaceChildren(
      h('div', { class: 'menu-head' },
        avatar(user.username, 'lg'),
        h('div', {},
          h('strong', {}, user.username),
          h('span', { class: 'menu-mail' }, user.email),
          user.role === 'admin' ? badge('Administratorius', 'admin') : null)),
      h('button', { type: 'button', role: 'menuitem', class: 'menu-item', onclick: () => { closeMenu(); changePassword(); } },
        icon('key', 16), 'Keisti slaptažodį'),
      h('button', { type: 'button', role: 'menuitem', class: 'menu-item', onclick: () => { closeMenu(); onLogout(); } },
        icon('logout', 16), 'Atsijungti'));
  }

  // ---------- Navigacija ----------

  function paintNav(activePath) {
    const items = [
      { id: 'home', label: 'Pradžia', href: link('/'), active: activePath === '/' || activePath.startsWith('/db') },
    ];
    items.push({ id: 'help', label: 'Kaip naudotis', href: '#/help', active: activePath === '/help' });
    if (isAdmin()) items.push({ id: 'admin', label: 'Administravimas', href: '#/admin', active: activePath.startsWith('/admin') });

    nav.replaceChildren(...items.map((item) =>
      h('a', { href: item.href, class: 'nav-link', 'aria-current': item.active ? 'page' : null }, item.label)));
  }

  function paintBanner() {
    banner.hidden = !state.as;
    if (!state.as) { banner.replaceChildren(); return; }

    banner.replaceChildren(
      icon('shield', 16),
      h('span', {}, 'Administratoriaus režimas: dirbate su vartotojo ', h('strong', {}, state.asName || `#${state.as}`), ' duomenimis.'),
      h('button', { type: 'button', class: 'btn ghost sm', onclick: () => navigate(`/admin/users/${state.as}`) }, 'Baigti'));
  }

  // ---------- Slaptažodžio keitimas ----------

  async function changePassword() {
    const current = textField({
      name: 'currentPassword', label: 'Dabartinis slaptažodis', type: 'password', autocomplete: 'current-password',
      maxlength: LIMITS.passwordMax, validate: (v) => (v ? null : 'Įveskite dabartinį slaptažodį.'),
    });
    const next = textField({
      name: 'newPassword', label: 'Naujas slaptažodis', type: 'password', autocomplete: 'new-password',
      maxlength: LIMITS.passwordMax, validate: (v) => rules.password(v, state.user.username, state.user.email),
    });
    const confirm = textField({
      name: 'confirmPassword', label: 'Pakartokite naują slaptažodį', type: 'password', autocomplete: 'new-password',
      maxlength: LIMITS.passwordMax, validate: (v) => rules.confirm(v, next.value),
    });
    const meter = passwordMeter(() => next.value);
    next.input.addEventListener('input', () => { meter.update(); if (confirm.value) confirm.check(); });
    next.el.append(meter.el);

    const ok = await openDialog({
      title: 'Keisti slaptažodį',
      okLabel: 'Pakeisti slaptažodį',
      body: [current.el, next.el, confirm.el],
      onSubmit: async () => {
        const results = [current.check(), next.check(), confirm.check()];
        if (results.some((good) => !good)) throw new Error('Patikrinkite pažymėtus laukus.');

        try {
          await api('POST', '/api/auth/change-password', {
            currentPassword: current.value, newPassword: next.value, confirmPassword: confirm.value,
          });
        } catch (e) {
          const map = { currentPassword: current, newPassword: next, confirmPassword: confirm };
          for (const [key, message] of Object.entries(e.fields || {})) map[key]?.setError(message);
          throw e;
        }
      },
    });
    if (ok) toast('Slaptažodis pakeistas.');
  }

  // ---------- Struktūra ----------

  const root = h('div', { class: 'shell' },
    h('a', { class: 'skip', href: '#main', onclick: (e) => { e.preventDefault(); outlet.focus(); } }, 'Eiti į turinį'),
    h('header', { class: 'topbar' },
      h('a', { class: 'brand', href: link('/'), 'aria-label': 'LtSql Studio pradžia' }, logo(30), h('span', {}, 'LtSql Studio')),
      nav,
      h('div', { class: 'spacer' }),
      themeButton(),
      h('div', { class: 'user' }, menuButton, menu)),
    banner,
    outlet);

  app.replaceChildren(root);
  paintUser();

  return {
    outlet,
    setActive(path) {
      paintNav(path);
      paintBanner();
      root.querySelector('.brand').setAttribute('href', link('/'));
    },
    refreshUser: paintUser,
  };
}
