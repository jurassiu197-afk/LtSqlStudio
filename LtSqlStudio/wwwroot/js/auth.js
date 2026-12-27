'use strict';

import { h, api, state, sleep, prefersReducedMotion, highlightSql, ApiError, toast } from './core.js';
import { rules, passwordChecks, passwordStrength, strengthLabels, LIMITS } from './rules.js';
import { icon, logo, themeButton } from './ui.js';

/* =====================================================================
   Prisijungimo ir registracijos ekranas.
   Kairėje – gyva demonstracija: klausimas lietuviškai tampa SQL,
   o SQL – lentele. Dešinėje – forma su tikrinimu rašant.
   ===================================================================== */

const EXAMPLES = [
  {
    q: 'Kiek klientų gyvena Kaune?',
    sql: "SELECT COUNT(*) AS kiekis\nFROM `klientai`\nWHERE `miestas` = 'Kaunas';",
    cols: ['kiekis'],
    rows: [['3']],
  },
  {
    q: 'Penki brangiausi šių metų užsakymai',
    sql: 'SELECT `produktas`, `kaina`\nFROM `uzsakymai`\nWHERE YEAR(`uzsakymo_data`) = YEAR(CURDATE())\nORDER BY `kaina` DESC\nLIMIT 5;',
    cols: ['produktas', 'kaina'],
    rows: [['Nešiojamas kompiuteris', '1199'], ['Nešiojamas kompiuteris', '999'], ['Telefonas', '720'], ['Telefonas', '650'], ['Planšetė', '320']],
  },
  {
    q: 'Kurie klientai dar nieko nenupirko?',
    sql: 'SELECT k.`vardas`, k.`pavarde`\nFROM `klientai` k\nLEFT JOIN `uzsakymai` u\n  ON u.`klientas_id` = k.`id`\nWHERE u.`id` IS NULL;',
    cols: ['vardas', 'pavarde'],
    rows: [['Lukas', 'Mockus'], ['Austėja', 'Petrauskaitė'], ['Domantas', 'Norkus']],
  },
];

// ---------- Demonstracija ----------

function createStage() {
  const question = h('span', { class: 'typed' });
  const sqlCode = h('code');
  const result = h('div', { class: 'stage-result' });

  const conduit = () => h('div', { class: 'conduit' }, h('i'), h('i'), h('i'));

  const stage = h('div', { class: 'stage', 'aria-hidden': 'true', 'data-phase': 'q' },
    h('div', { class: 'stage-bar' },
      h('span', { class: 'dots' }, h('i'), h('i'), h('i')),
      h('span', { class: 'stage-title' }, 'pavyzdys')),
    h('div', { class: 'lane lane-q' },
      h('span', { class: 'lane-label' }, 'Klausimas'),
      h('p', { class: 'lane-text' }, question, h('i', { class: 'caret' }))),
    conduit(),
    h('div', { class: 'lane lane-s' },
      h('span', { class: 'lane-label' }, 'SQL'),
      h('pre', { class: 'lane-sql' }, sqlCode)),
    conduit(),
    h('div', { class: 'lane lane-r' },
      h('span', { class: 'lane-label' }, 'Atsakymas'),
      result));

  const showTable = (example, rowCount) => {
    const head = h('thead', {}, h('tr', {}, ...example.cols.map((c) => h('th', {}, c))));
    const body = h('tbody', {}, ...example.rows.slice(0, rowCount).map((row) =>
      h('tr', { class: 'row-in' }, ...row.map((cell, i) => h('td', { class: /^\d+$/.test(cell) ? 'num' : '' }, cell)))));
    result.replaceChildren(h('table', { class: 'mini-grid' }, head, body));
  };

  const showStatic = (example) => {
    question.textContent = example.q;
    sqlCode.replaceChildren(highlightSql(example.sql));
    showTable(example, example.rows.length);
    stage.dataset.phase = 'result';
    stage.classList.add('static');
  };

  // Laukimas, kuris sustoja, kai kortelė paslėpta, ir nutrūksta, kai ekranas uždaromas.
  const wait = async (ms) => {
    await sleep(ms);
    while (document.hidden && stage.isConnected) await sleep(400);
    return stage.isConnected;
  };

  async function play(example) {
    question.textContent = '';
    sqlCode.replaceChildren();
    result.replaceChildren();
    stage.dataset.phase = 'q';
    if (!(await wait(500))) return false;

    for (let i = 1; i <= example.q.length; i++) {
      question.textContent = example.q.slice(0, i);
      if (!(await wait(32 + Math.random() * 34))) return false;
    }

    if (!(await wait(420))) return false;
    stage.dataset.phase = 'flow';
    if (!(await wait(1000))) return false;

    stage.dataset.phase = 'sql';
    for (let i = 2; i <= example.sql.length + 1; i += 2) {
      sqlCode.replaceChildren(highlightSql(example.sql.slice(0, i)));
      if (!(await wait(15))) return false;
    }

    if (!(await wait(420))) return false;
    stage.dataset.phase = 'flow2';
    if (!(await wait(800))) return false;

    stage.dataset.phase = 'result';
    for (let n = 1; n <= example.rows.length; n++) {
      showTable(example, n);
      if (!(await wait(210))) return false;
    }

    if (!(await wait(3600))) return false;
    stage.dataset.phase = 'out';
    return wait(520);
  }

  async function loop() {
    let i = 0;
    while (stage.isConnected) {
      if (!(await play(EXAMPLES[i % EXAMPLES.length]))) return;
      i += 1;
    }
  }

  if (prefersReducedMotion()) showStatic(EXAMPLES[0]);
  else queueMicrotask(loop);

  return stage;
}

// ---------- Formos laukai ----------

export function textField({ name, label, type = 'text', autocomplete, maxlength, validate, hint, autofocus }) {
  const errorId = `err-${name}`;
  const input = h('input', {
    id: `f-${name}`, name, type, autocomplete, maxlength, spellcheck: 'false',
    autocapitalize: 'none', 'aria-describedby': errorId, autofocus: autofocus || undefined,
  });
  const error = h('p', { class: 'field-error', id: errorId });
  const wrap = h('div', { class: 'input-wrap' }, input);
  const root = h('div', { class: 'field' },
    h('label', { for: input.id, class: 'field-label' }, label),
    wrap, error,
    hint ? h('p', { class: 'hint' }, hint) : null);

  let touched = false;
  const api_ = {
    el: root, input, wrap,
    get value() { return input.value; },
    setError(message) {
      error.textContent = message || '';
      root.classList.toggle('invalid', !!message);
      input.setAttribute('aria-invalid', message ? 'true' : 'false');
    },
    check() {
      const message = validate ? validate(input.value) : null;
      api_.setError(message);
      return !message;
    },
  };

  // Klaidą rodome, kai vartotojas palieka netuščią lauką, o vėliau – kiekvieną kartą keičiant reikšmę.
  input.addEventListener('blur', () => { if (input.value) { touched = true; api_.check(); } });
  input.addEventListener('input', () => { if (touched || root.classList.contains('invalid')) api_.check(); });

  if (type === 'password') {
    const toggle = h('button', {
      type: 'button', class: 'reveal', 'aria-label': 'Rodyti slaptažodį', 'aria-pressed': 'false',
      onclick: () => {
        const show = input.type === 'password';
        input.type = show ? 'text' : 'password';
        toggle.setAttribute('aria-pressed', String(show));
        toggle.setAttribute('aria-label', show ? 'Slėpti slaptažodį' : 'Rodyti slaptažodį');
        toggle.replaceChildren(icon(show ? 'eye-off' : 'eye', 18));
      },
    }, icon('eye', 18));
    wrap.append(toggle);
  }

  return api_;
}

function checkbox({ name, label }) {
  const errorId = `err-${name}`;
  const input = h('input', { type: 'checkbox', id: `f-${name}`, name, 'aria-describedby': errorId });
  const error = h('p', { class: 'field-error', id: errorId });
  const root = h('div', { class: 'field check' },
    h('label', { class: 'check-row', for: input.id }, input, h('span', { class: 'box', 'aria-hidden': 'true' }, icon('check', 14)), h('span', {}, label)),
    error);
  return {
    el: root, input,
    get checked() { return input.checked; },
    setError(message) {
      error.textContent = message || '';
      root.classList.toggle('invalid', !!message);
    },
  };
}

export function passwordMeter(getValue) {
  const bars = [0, 1, 2, 3].map(() => h('i'));
  const label = h('span', { class: 'meter-label' });
  const checks = h('ul', { class: 'pw-checks' });
  const root = h('div', { class: 'pw-meter', 'aria-live': 'polite' },
    h('div', { class: 'meter' }, h('div', { class: 'meter-bars' }, ...bars), label), checks);

  const update = () => {
    const value = getValue();
    const score = passwordStrength(value);
    bars.forEach((bar, i) => {
      bar.className = i < score ? `on s${score}` : '';
    });
    label.textContent = value ? strengthLabels[score] : '';
    checks.replaceChildren(...passwordChecks(value).map((c) =>
      h('li', { class: c.ok ? 'ok' : '' }, icon(c.ok ? 'check' : 'x', 13), c.label)));
  };

  update();
  return { el: root, update };
}

// ---------- Ekranas ----------

export function mountAuth(container, { mode: startMode, onAuthenticated }) {
  let mode = startMode;
  const card = h('div', { class: 'auth-card' });

  function setMode(next) {
    if (next === mode) return;
    mode = next;
    history.replaceState(null, '', mode === 'register' ? '#/register' : '#/login');
    card.classList.add('swap-out');
    setTimeout(() => {
      renderCard();
      card.classList.remove('swap-out');
      card.classList.add('swap-in');
      setTimeout(() => card.classList.remove('swap-in'), 320);
    }, 140);
  }

  function renderCard() {
    card.replaceChildren(mode === 'login' ? loginForm() : registerForm());
    const first = card.querySelector('input');
    if (first) first.focus({ preventScroll: true });
  }

  const switchLink = (text, target, action) =>
    h('p', { class: 'switch' }, text + ' ', h('button', { type: 'button', class: 'link', onclick: () => setMode(target) }, action));

  function submitHandler(button, banner, action, fieldMap) {
    return async (event) => {
      event.preventDefault();
      banner.hidden = true;
      if (button.disabled) return;
      if (!action.validate()) return;

      const label = button.textContent;
      button.disabled = true;
      button.classList.add('busy');
      button.textContent = action.busy;
      try {
        const user = await action.send();
        state.user = user;
        state.hasUsers = true;
        onAuthenticated();
      } catch (e) {
        let placed = false;
        if (e instanceof ApiError && e.fields) {
          for (const [key, message] of Object.entries(e.fields)) {
            if (fieldMap[key]) { fieldMap[key].setError(message); placed = true; }
          }
          const firstInvalid = card.querySelector('.invalid input');
          if (firstInvalid) firstInvalid.focus();
        }
        if (!placed) {
          banner.textContent = e.message;
          banner.hidden = false;
        }
        button.disabled = false;
        button.classList.remove('busy');
        button.textContent = label;
      }
    };
  }

  function loginForm() {
    const identifier = textField({
      name: 'identifier', label: 'Vartotojo vardas arba el. paštas', autocomplete: 'username', maxlength: 190,
      validate: (v) => (v.trim() ? null : 'Įveskite vartotojo vardą arba el. paštą.'),
    });
    const password = textField({
      name: 'password', label: 'Slaptažodis', type: 'password', autocomplete: 'current-password', maxlength: 128,
      validate: (v) => (v ? null : 'Įveskite slaptažodį.'),
    });
    const remember = checkbox({ name: 'remember', label: 'Prisiminti mane šiame įrenginyje' });
    const banner = h('p', { class: 'form-banner', role: 'alert', hidden: true });
    const button = h('button', { type: 'submit', class: 'btn primary block' }, 'Prisijungti');

    const form = h('form', { class: 'auth-form', novalidate: true },
      h('header', {}, h('h2', {}, 'Prisijunkite'), h('p', { class: 'sub' }, 'Tęskite darbą su savo duomenų bazėmis.')),
      state.hasUsers ? null : h('div', { class: 'callout' },
        h('strong', {}, 'Dar nėra nė vienos paskyros.'),
        h('span', {}, ' Sukurkite pirmąją – ji taps administratoriaus paskyra.')),
      banner, identifier.el, password.el, remember.el, button,
      switchLink('Neturite paskyros?', 'register', 'Registruotis'),
      h('p', { class: 'fine' }, 'Pamiršote slaptažodį? Administratorius gali nustatyti naują.'));

    form.addEventListener('submit', submitHandler(button, banner, {
      busy: 'Jungiuosi…',
      validate: () => {
        const a = identifier.check();
        const b = password.check();
        if (!a) identifier.input.focus(); else if (!b) password.input.focus();
        return a && b;
      },
      send: () => api('POST', '/api/auth/login', {
        identifier: identifier.value.trim(), password: password.value, remember: remember.checked,
      }),
    }, { identifier, password }));

    return form;
  }

  function registerForm() {
    const first = !state.hasUsers;
    const username = textField({
      name: 'username', label: 'Vartotojo vardas', autocomplete: 'username', maxlength: LIMITS.usernameMax,
      validate: (v) => rules.username(v, { first }),
      hint: `${LIMITS.usernameMin}–${LIMITS.usernameMax} simboliai: lotyniškos raidės, skaičiai, taškas, brūkšnelis, pabraukimas.`,
    });
    const email = textField({
      name: 'email', label: 'El. paštas', type: 'email', autocomplete: 'email', maxlength: LIMITS.emailMax,
      validate: rules.email,
    });
    const password = textField({
      name: 'password', label: 'Slaptažodis', type: 'password', autocomplete: 'new-password', maxlength: LIMITS.passwordMax,
      validate: (v) => rules.password(v, username.value, email.value),
    });
    const confirm = textField({
      name: 'confirmPassword', label: 'Pakartokite slaptažodį', type: 'password', autocomplete: 'new-password', maxlength: LIMITS.passwordMax,
      validate: (v) => rules.confirm(v, password.value),
    });
    const terms = checkbox({
      name: 'acceptTerms',
      label: 'Suprantu, kad klausimai ir lentelių struktūra su kelių eilučių pavyzdžiais siunčiami DI paslaugai. Į bazes nedėsiu asmens duomenų.',
    });
    const meter = passwordMeter(() => password.value);
    password.input.addEventListener('input', () => {
      meter.update();
      if (confirm.value) confirm.check();
    });
    password.el.append(meter.el);

    const banner = h('p', { class: 'form-banner', role: 'alert', hidden: true });
    const button = h('button', { type: 'submit', class: 'btn primary block' }, 'Sukurti paskyrą');

    const form = h('form', { class: 'auth-form', novalidate: true },
      h('header', {}, h('h2', {}, 'Sukurkite paskyrą'),
        h('p', { class: 'sub' }, 'Kiekvienas vartotojas mato tik savo duomenų bazes.')),
      first ? h('div', { class: 'callout' },
        h('strong', {}, 'Tai pirmoji paskyra.'),
        h('span', {}, ' Ji taps administratoriaus paskyra.')) : null,
      banner, username.el, email.el, password.el, confirm.el, terms.el, button,
      switchLink('Jau turite paskyrą?', 'login', 'Prisijungti'));

    form.addEventListener('submit', submitHandler(button, banner, {
      busy: 'Kuriu paskyrą…',
      validate: () => {
        terms.setError(terms.checked ? null : 'Norėdami tęsti, pažymėkite, kad susipažinote.');
        const results = [username.check(), email.check(), password.check(), confirm.check(), terms.checked];
        if (results.some((ok) => !ok)) {
          const firstInvalid = form.querySelector('.invalid input');
          if (firstInvalid) firstInvalid.focus();
          return false;
        }
        return true;
      },
      send: () => api('POST', '/api/auth/register', {
        username: username.value.trim(), email: email.value.trim(), password: password.value,
        confirmPassword: confirm.value, acceptTerms: terms.checked,
      }),
    }, { username, email, password, confirmPassword: confirm, acceptTerms: terms }));

    return form;
  }

  renderCard();

  container.replaceChildren(
    h('div', { class: 'auth' },
      h('section', { class: 'auth-hero' },
        h('div', { class: 'brand' }, logo(34), h('span', {}, 'LtSql Studio')),
        h('h1', {}, 'Klausk savo duomenų lietuviškai.'),
        h('p', { class: 'lead' }, 'Parašyk klausimą kaip draugui. Programa paverčia jį SQL, įvykdo ir parodo lentelę.'),
        createStage()),
      h('section', { class: 'auth-panel' },
        h('div', { class: 'auth-tools' }, themeButton()),
        card)));

  return () => {};
}
