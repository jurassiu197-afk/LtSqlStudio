'use strict';

import {
  h, api, dbUrl, toast, openDialog, recordsText, formatCell, highlightSql,
} from './core.js';
import { buildCreateWizard } from './wizard.js';

/* =====================================================================
   DI skydelis. Trys veiksmai vienoje vietoje:
     - „Lietuviškai“: klausimas -> SQL -> rezultatų lentelė. Atidarius konkrečią bazę, DI gali ir
       pasiūlyti duomenų pakeitimą (pridėti, pakeisti, ištrinti), bet jis įvykdomas tik po patvirtinimo.
     - „SQL“: tiesiogiai įvedama SELECT užklausa (tik skaitymas).
     - „Nauja bazė“: bazės pavadinimas -> stulpeliai ir eilutės -> patvirtinimas -> sukūrimas.
   Naudojamas pradžios puslapyje (visos bazės) ir vienos bazės puslapyje.
   ===================================================================== */

const askUrl = (db) => (db ? `${dbUrl(db)}/ask` : '/api/ask');
const runUrl = (db) => (db ? `${dbUrl(db)}/run-sql` : '/api/run-sql');

const MODE_LABELS = { ask: 'Lietuviškai', sql: 'SQL', create: 'Nauja bazė' };

/** Pakeitimų rūšys: antraštės, veiksmažodžių formos (vienaskaita / kelios / daug) ir mygtukų tekstai. */
const KINDS = {
  delete: {
    badge: 'Trynimas', title: 'Ištrinti įrašus?', ok: 'Taip, ištrinti',
    future: ['Bus ištrintas', 'Bus ištrinti', 'Bus ištrinta'],
    past: ['Ištrintas', 'Ištrinti', 'Ištrinta'],
  },
  update: {
    badge: 'Keitimas', title: 'Pakeisti įrašus?', ok: 'Taip, pakeisti',
    future: ['Bus pakeistas', 'Bus pakeisti', 'Bus pakeista'],
    past: ['Pakeistas', 'Pakeisti', 'Pakeista'],
  },
  insert: {
    badge: 'Pridėjimas', title: 'Pridėti įrašus?', ok: 'Taip, pridėti',
    future: ['Bus pridėtas', 'Bus pridėti', 'Bus pridėta'],
    past: ['Pridėtas', 'Pridėti', 'Pridėta'],
  },
};

/** Lietuviško daugiskaitos formos numeris: 0 – 1 įrašas, 1 – 2 įrašai, 2 – 10 įrašų. */
function formIndex(n) {
  const mod10 = n % 10;
  const mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return 0;
  if (mod10 >= 2 && mod10 <= 9 && !(mod100 >= 11 && mod100 <= 19)) return 1;
  return 2;
}

const rowsInTable = (table) => (table ? ` lentelėje „${table}“` : '');

function downloadCsv(result) {
  const escape = (value) => {
    if (value === null || value === undefined) return '';
    const text = String(value);
    return /[",;\n\r]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
  };
  const lines = [result.columns.map(escape).join(';'), ...result.rows.map((row) => row.map(escape).join(';'))];
  // BOM, kad Excel teisingai atpažintų lietuviškas raides
  const blob = new Blob(['\uFEFF' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const link = h('a', { href: url, download: 'rezultatai.csv' });
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 2000);
}

/**
 * @param {object} options
 * @param {string|null} options.db  bazės pavadinimas arba null (visos vartotojo bazės)
 * @param {string[]} options.suggestions  pasiūlymai po lauku
 * @param {() => void} options.onAnswered  iškviečiama, kai gautas atsakymas (istorijai atnaujinti)
 * @param {string[]} options.modes  kokius veiksmus rodyti: ask, sql, create
 * @param {string|null} options.startMode  kuris veiksmas pasirinktas iš pradžių
 * @param {(name: string) => void} options.onCreated  iškviečiama, kai sukurta nauja duomenų bazė
 * @param {() => void} options.onDataChanged  iškviečiama, kai patvirtintas ir įvykdytas duomenų pakeitimas
 */
export function createQueryPanel({
  db = null, suggestions = [], onAnswered = () => {}, modes = ['ask', 'sql'], startMode = null,
  onCreated = () => {}, onDataChanged = () => {},
} = {}) {
  const q = {
    mode: startMode && modes.includes(startMode) ? startMode : modes[0],
    scope: db, question: '', shown: '', loading: false, phase: 0,
    response: null, sqlText: '', resultDb: db, runResult: null, runError: null, fatal: null, editing: false,
    info: null,                // pranešimas vietoj atsakymo (pvz., istorijos pakeitimas)
    change: null,              // DI pasiūlytas, bet dar nepatvirtintas pakeitimas
    changeStatus: null,        // pending | applied | cancelled
    changeOutcome: '',
    wizard: null,              // bazės kūrimo forma
  };

  let phaseTimer = 0;
  let chipsEl = null;

  // ---------- Įvesties dalis ----------

  const textarea = h('textarea', {
    id: 'question-' + Math.random().toString(36).slice(2, 7),
    rows: '2',
    maxlength: '500',
    spellcheck: 'false',
    oninput: (e) => { q.question = e.target.value; grow(); },
    onkeydown: (e) => {
      if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
        e.preventDefault();
        submit();
      }
    },
  });

  const submitButton = h('button', { type: 'submit', class: 'btn primary' }, 'Klausti');
  const hint = h('span', { class: 'hint' });
  const modeButtons = Object.fromEntries(modes.map((mode) => [mode,
    h('button', {
      type: 'button', role: 'tab', 'data-mode': mode, onclick: () => setMode(mode),
    }, MODE_LABELS[mode])]));
  const scopeLabel = h('span', { class: 'scope-label' });

  const form = h('form', { class: 'console', onsubmit: (e) => { e.preventDefault(); submit(); } },
    h('div', { class: 'console-head' },
      modes.length > 1
        ? h('div', { class: 'seg', role: 'tablist', 'aria-label': 'Ką norite daryti' }, ...Object.values(modeButtons))
        : h('span', { class: 'single-mode' }, MODE_LABELS[modes[0]]),
      scopeLabel),
    h('label', { class: 'sr-only', for: textarea.id }, 'Klausimas, SQL užklausa arba naujos bazės pavadinimas'),
    textarea,
    h('div', { class: 'console-foot' }, hint, submitButton));

  const answerEl = h('section', { class: 'answer', 'aria-live': 'polite' });
  chipsEl = h('div', { class: 'chips' });
  const el = h('div', { class: 'query-panel' }, form, chipsEl, answerEl);

  function grow() {
    textarea.style.height = 'auto';
    textarea.style.height = Math.min(220, textarea.scrollHeight) + 'px';
  }

  function updateChrome() {
    const sqlMode = q.mode === 'sql';
    const createMode = q.mode === 'create';

    for (const [mode, button] of Object.entries(modeButtons))
      button.setAttribute('aria-selected', String(mode === q.mode));

    textarea.classList.toggle('is-sql', sqlMode);
    textarea.setAttribute('maxlength', createMode ? '40' : '500');

    if (sqlMode) textarea.placeholder = 'SELECT * FROM `lentelė` WHERE ...';
    else if (createMode) textarea.placeholder = 'Naujos duomenų bazės pavadinimas, pvz.: parduotuve';
    else textarea.placeholder = q.scope
      ? 'Pavyzdžiui: Kiek klientų gyvena Kaune? Arba: Ištrink neapmokėtus užsakymus'
      : 'Paklauskite apie bet kurią savo duomenų bazę…';

    if (createMode) submitButton.textContent = 'Toliau';
    else submitButton.textContent = q.loading ? (sqlMode ? 'Vykdau…' : 'Klausiu…') : (sqlMode ? 'Vykdyti SQL' : 'Klausti');
    submitButton.disabled = q.loading;
    submitButton.classList.toggle('busy', q.loading);

    if (sqlMode) hint.textContent = 'Ctrl + Enter. Leidžiamos tik SELECT užklausos.';
    else if (createMode) hint.textContent = 'Įveskite pavadinimą ir spauskite „Toliau“. Stulpelius ir eilutes nurodysite kitame žingsnyje.';
    else if (q.scope) hint.textContent = 'Ctrl + Enter. DI gali ieškoti, pridėti, keisti ir trinti įrašus. Prieš keisdamas duomenis, jis visada paprašys patvirtinimo.';
    else hint.textContent = 'Ctrl + Enter. Ieškoma visose bazėse. Duomenims keisti atidarykite konkrečią bazę.';

    // Kūrimo veiksmas jau pavadintas mygtuke, todėl papildomo užrašo nereikia.
    scopeLabel.textContent = createMode ? '' : (q.scope ? `Bazė: ${q.scope}` : 'Visos jūsų bazės');
    scopeLabel.classList.toggle('all', !q.scope && !createMode);

    chipsEl.replaceChildren(...(q.mode === 'ask' ? suggestions : []).map((text) =>
      h('button', {
        type: 'button', class: 'chip',
        onclick: () => { textarea.value = text; q.question = text; grow(); textarea.focus(); },
      }, text)));
  }

  function setMode(mode) {
    if (q.mode === mode) return;
    q.mode = mode;
    updateChrome();
    renderAnswer();
    textarea.focus();
  }

  // ---------- Vykdymas ----------

  /** Jei buvo pasiūlytas, bet nepatvirtintas pakeitimas, jis tyliai atšaukiamas. */
  function dropPendingChange() {
    if (q.change && q.changeStatus === 'pending') {
      api('DELETE', `/api/changes/${q.change.id}`).catch(() => {});
    }
    q.change = null;
    q.changeStatus = null;
  }

  async function submit() {
    const text = textarea.value.trim();
    if (!text || q.loading) return;

    if (q.mode === 'create') {
      startCreate(text);
      return;
    }

    dropPendingChange();
    q.question = text;
    q.shown = text;
    q.loading = true;
    q.phase = 0;
    q.response = null;
    q.runResult = null;
    q.runError = null;
    q.fatal = null;
    q.info = null;
    q.editing = false;
    q.resultDb = q.scope;
    updateChrome();
    renderAnswer();

    clearTimeout(phaseTimer);
    phaseTimer = setTimeout(() => { q.phase = 1; if (q.loading) renderAnswer(); }, 1500);

    try {
      if (q.mode === 'sql') {
        q.response = { sql: text, explanation: null };
        q.sqlText = text;
        try {
          q.runResult = await api('POST', runUrl(q.scope), { sql: text });
        } catch (e) {
          q.runError = e.message;
        }
      } else {
        const response = await api('POST', askUrl(q.scope), { question: text });
        q.response = response;
        q.sqlText = response.sql || '';
        q.runResult = response.result;
        q.runError = response.error;
        if (response.change) {
          q.change = response.change;
          q.changeStatus = 'pending';
        }
        onAnswered();
      }
    } catch (e) {
      q.fatal = e.message;
    } finally {
      clearTimeout(phaseTimer);
      q.loading = false;
      updateChrome();
      renderAnswer(true);
    }
  }

  async function runEdited() {
    const sql = q.sqlText.trim();
    if (!sql) return;
    q.editing = false;
    q.runError = null;
    try {
      q.runResult = await api('POST', runUrl(q.resultDb), { sql });
    } catch (e) {
      q.runResult = null;
      q.runError = e.message;
    }
    renderAnswer(true);
  }

  /** Paleidžia anksčiau sugeneruotą užklausą iš istorijos (DI nekviečiama, kvota neeikvojama). */
  async function runSaved(item) {
    const target = item.db === '*' ? null : item.db;
    dropPendingChange();
    q.mode = 'ask';
    q.shown = item.question;
    textarea.value = item.question;
    q.question = item.question;
    grow();
    q.fatal = null;
    q.info = null;
    q.editing = false;
    q.resultDb = target;
    q.response = { sql: item.sql, explanation: item.explanation };
    q.sqlText = item.sql || '';
    q.runResult = null;
    q.runError = null;
    updateChrome();

    // Duomenų keitimo niekada nevykdome iš istorijos: klausimas įrašomas į lauką, o pakeitimą DI paruošia iš naujo.
    if (/^\s*(insert|update|delete)\b/i.test(item.sql || '')) {
      q.response = null;
      q.info = {
        text: 'Tai buvo duomenų keitimo užklausa, todėl iš istorijos ji nepaleidžiama.',
        hint: target && target !== q.scope
          ? `Klausimas įrašytas į lauką. Pasirinkite bazę „${target}“ ir spauskite „Klausti“ – DI paruoš pakeitimą ir paprašys patvirtinimo.`
          : 'Klausimas įrašytas į lauką. Jei norite jį pakartoti, spauskite „Klausti“ – DI paruoš pakeitimą ir paprašys patvirtinimo.',
      };
      renderAnswer();
      return;
    }

    if (!item.sql) {
      // Anksčiau DI nesudarė užklausos – paklausiame iš naujo.
      if (target === q.scope) { submit(); return; }
      q.response = null;
      renderAnswer();
      return;
    }

    q.loading = true;
    renderAnswer();
    try {
      q.runResult = await api('POST', runUrl(target), { sql: item.sql });
    } catch (e) {
      q.runError = e.message;
    } finally {
      q.loading = false;
      renderAnswer(true);
      updateChrome();
    }
  }

  // ---------- Naujos bazės kūrimas ----------

  function startCreate(text) {
    const name = text.trim();
    q.info = null;

    if (!/^[\p{L}\p{N}_-]{1,40}$/u.test(name)) {
      q.wizard = null;
      q.fatal = 'Pavadinime leidžiamos raidės, skaičiai, brūkšnelis ir pabraukimas (iki 40 simbolių, be tarpų).';
      renderAnswer();
      return;
    }

    q.fatal = null;
    q.wizard = buildCreateWizard({
      name,
      onCancel: () => { q.wizard = null; renderAnswer(); textarea.focus(); },
      onCreated: (created) => {
        q.wizard = null;
        textarea.value = '';
        q.question = '';
        grow();
        renderAnswer();
        onCreated(created);
      },
    });
    renderAnswer();
    q.wizard.focusFirst();
  }

  // ---------- Pakeitimo patvirtinimas ----------

  async function confirmChange() {
    const change = q.change;
    if (!change || q.changeStatus !== 'pending') return;
    const kind = KINDS[change.kind] || KINDS.update;
    let applied = null;

    const ok = await openDialog({
      title: kind.title,
      okLabel: kind.ok,
      danger: change.kind === 'delete' || change.affectsAllRows,
      wide: true,
      body: [
        h('p', {}, changeSentence(change)),
        h('pre', { class: 'sql-view dlg-sql', tabindex: '0', 'aria-label': 'SQL užklausa, kuri bus įvykdyta' },
          h('code', {}, highlightSql(change.sql))),
        change.affectsAllRows
          ? h('p', { class: 'change-warn' }, 'Užklausoje nėra sąlygos, todėl bus paveiktos visos lentelės eilutės.')
          : null,
        change.kind === 'delete'
          ? h('p', { class: 'hint' }, 'Ištrintų įrašų atkurti negalima.')
          : h('p', { class: 'hint' }, 'Pakeitimą įvykdysime tik dabar, paspaudus mygtuką.'),
      ],
      onSubmit: async () => { applied = await api('POST', `/api/changes/${encodeURIComponent(change.id)}/apply`); },
    });
    if (!ok || !applied) return;

    const index = formIndex(applied.affectedRows);
    q.changeStatus = 'applied';
    q.changeOutcome = `${kind.past[index]} ${recordsText(applied.affectedRows)}${rowsInTable(applied.table || change.table)}.`;
    toast(q.changeOutcome);
    renderAnswer();
    onAnswered();
    onDataChanged();
  }

  async function cancelChange() {
    const change = q.change;
    if (!change || q.changeStatus !== 'pending') return;
    q.changeStatus = 'cancelled';
    renderAnswer();
    try {
      await api('DELETE', `/api/changes/${encodeURIComponent(change.id)}`);
    } catch { /* pakeitimas jau negalioja – nieko daugiau daryti nereikia */ }
    onAnswered();
  }

  function changeSentence(change) {
    const kind = KINDS[change.kind] || KINDS.update;
    if (change.kind === 'insert') {
      return `${kind.future[formIndex(change.affectedRows)]} ${recordsText(change.affectedRows)}${rowsInTable(change.table)}.`;
    }
    if (change.affectedRows === 0) return `Pagal šią sąlygą${rowsInTable(change.table)} įrašų nerasta, todėl nieko nepakeisime.`;
    return `${kind.future[formIndex(change.affectedRows)]} ${recordsText(change.affectedRows)}${rowsInTable(change.table)}.`;
  }

  // ---------- Atsakymo piešimas ----------

  function renderAnswer(animate = false) {
    answerEl.replaceChildren(...buildAnswer(animate));
  }

  function thinking() {
    const labels = ['Verčiu klausimą į SQL', 'Vykdau užklausą'];
    const label = q.mode === 'sql' ? 'Vykdau užklausą' : labels[q.phase];
    return h('div', { class: 'thinking ' + (q.phase === 1 || q.mode === 'sql' ? 'phase-sql' : 'phase-lt'), role: 'status' },
      h('span', { class: 'thinking-dots', 'aria-hidden': 'true' }, h('i'), h('i'), h('i'), h('i'), h('i')),
      h('span', {}, label + '…'));
  }

  function buildAnswer(animate) {
    if (q.mode === 'create') {
      if (q.fatal) return [h('div', { class: 'notice error', role: 'alert' }, q.fatal)];
      return q.wizard ? [q.wizard] : [];
    }

    if (q.loading && !q.response) return [thinking()];
    if (q.fatal) return [h('div', { class: 'notice error', role: 'alert' }, q.fatal)];

    if (q.info) {
      return [h('div', { class: 'notice' },
        h('p', {}, q.info.text),
        q.info.hint ? h('p', { class: 'hint' }, q.info.hint) : null)];
    }

    const response = q.response;
    if (!response) return [];

    if (response.sql === null || response.sql === undefined) {
      return [h('div', { class: 'notice' }, response.explanation || 'Šio klausimo nepavyko paversti užklausa.')];
    }

    const nodes = [buildGloss()];
    if (q.loading) nodes.push(thinking());
    if (q.change) nodes.push(buildChangeCard());
    if (q.runError) nodes.push(h('div', { class: 'notice error', role: 'alert' }, q.runError));
    if (q.runResult) nodes.push(buildResult(q.runResult, animate));
    return nodes;
  }

  /** Klausimas lietuviškai (jūros spalva), po juo – SQL (gintaro spalva). */
  function buildGloss() {
    const showQuestion = q.mode === 'ask' || q.shown !== q.sqlText;
    const isChange = Boolean(q.change);

    let sqlBlock;
    if (q.editing && !isChange) {
      const editor = h('textarea', {
        class: 'sql-editor', spellcheck: 'false', rows: '3',
        'aria-label': 'SQL užklausa. Galite ją keisti.',
        oninput: (e) => {
          q.sqlText = e.target.value;
          e.target.style.height = 'auto';
          e.target.style.height = e.target.scrollHeight + 'px';
        },
        onkeydown: (e) => {
          if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); runEdited(); }
        },
      });
      editor.value = q.sqlText;
      requestAnimationFrame(() => {
        editor.style.height = editor.scrollHeight + 'px';
        editor.focus();
      });
      sqlBlock = editor;
    } else {
      sqlBlock = h('pre', { class: 'sql-view' + (isChange ? ' is-change' : ''), tabindex: '0', 'aria-label': 'Sugeneruota SQL užklausa' },
        h('code', {}, highlightSql(q.sqlText)));
    }

    const copyButton = h('button', {
      type: 'button', class: 'btn quiet sm',
      onclick: async () => {
        try {
          await navigator.clipboard.writeText(q.sqlText);
          toast('SQL nukopijuota.');
        } catch {
          toast('Nepavyko nukopijuoti. Pažymėkite tekstą ir spauskite Ctrl + C.', 'error');
        }
      },
    }, 'Kopijuoti');

    const actions = h('div', { class: 'gloss-actions' },
      q.editing && !isChange
        ? [
          h('button', { type: 'button', class: 'btn ghost sm', onclick: () => { q.editing = false; renderAnswer(); } }, 'Atšaukti'),
          h('button', { type: 'button', class: 'btn primary sm', onclick: runEdited }, 'Vykdyti SQL'),
        ]
        : [
          copyButton,
          // Pakeitimo SQL redaguoti negalima: patvirtinama būtent ta užklausa, kurią patikrino serveris.
          isChange ? null
            : h('button', { type: 'button', class: 'btn ghost sm', onclick: () => { q.editing = true; renderAnswer(); } }, 'Redaguoti SQL'),
        ]);

    return h('div', { class: 'gloss' },
      showQuestion ? h('p', { class: 'gloss-question' }, q.shown) : null,
      showQuestion ? h('div', { class: 'gloss-flow', 'aria-hidden': 'true' }, h('i'), h('i'), h('i')) : null,
      h('div', { class: 'gloss-sql' },
        sqlBlock,
        h('div', { class: 'gloss-foot' },
          q.response.explanation ? h('p', { class: 'gloss-note' }, q.response.explanation) : h('span'),
          actions)));
  }

  /** Kortelė su DI pasiūlytu pakeitimu: kol vartotojas nepatvirtino, duomenys nekeičiami. */
  function buildChangeCard() {
    const change = q.change;
    const kind = KINDS[change.kind] || KINDS.update;

    if (q.changeStatus === 'applied') {
      return h('div', { class: 'notice change-done', role: 'status' },
        h('strong', {}, q.changeOutcome),
        h('p', { class: 'hint' }, 'Pakeitimas įrašytas į duomenų bazę.'));
    }

    if (q.changeStatus === 'cancelled') {
      return h('div', { class: 'notice', role: 'status' }, 'Pakeitimas atšauktas. Duomenys nepakeisti.');
    }

    const preview = change.preview;
    const nothing = change.kind !== 'insert' && change.affectedRows === 0;

    return h('section', { class: `change-card kind-${change.kind}`, 'aria-label': 'Pakeitimas laukia patvirtinimo' },
      h('header', { class: 'change-head' },
        h('span', { class: 'change-badge' }, kind.badge),
        h('h3', {}, 'Pakeitimas dar neįvykdytas')),
      h('p', { class: 'change-sum' }, changeSentence(change)),
      change.affectsAllRows
        ? h('p', { class: 'change-warn' }, 'Užklausoje nėra sąlygos, todėl bus paveiktos visos lentelės eilutės.')
        : null,
      preview && preview.rows.length > 0
        ? h('div', { class: 'change-preview' },
          h('p', { class: 'hint' }, preview.truncated
            ? `Dabar šios eilutės (rodomos tik pirmosios ${preview.rows.length}):`
            : 'Dabar šios eilutės:'),
          resultTable(preview, false))
        : null,
      h('p', { class: 'hint' }, 'Patvirtinti galima 10 minučių. Kol nepatvirtinsite, duomenys nebus pakeisti.'),
      h('div', { class: 'change-actions' },
        h('button', { type: 'button', class: 'btn ghost', onclick: cancelChange }, 'Atšaukti'),
        h('button', {
          type: 'button', class: change.kind === 'delete' ? 'btn danger' : 'btn primary',
          disabled: nothing || undefined, onclick: confirmChange,
        }, 'Patvirtinti…')));
  }

  function resultTable(result, animate) {
    const numeric = result.columns.map((_, i) =>
      result.rows.some((r) => r[i] !== null) && result.rows.every((r) => r[i] === null || typeof r[i] === 'number'));

    const head = h('thead', {}, h('tr', {},
      ...result.columns.map((name, i) => h('th', { class: numeric[i] ? 'num' : '', scope: 'col' }, name))));

    const body = h('tbody', {}, ...result.rows.map((row, r) => {
      const tr = h('tr', {}, ...row.map((value, i) =>
        h('td', { class: numeric[i] ? 'num' : (typeof value === 'string' && value.length > 40 ? 'text-cell' : '') },
          formatCell(value))));
      if (animate && r < 24) {
        tr.classList.add('row-in');
        tr.style.setProperty('--i', String(r));
      }
      return tr;
    }));

    return h('div', { class: 'table-wrap', tabindex: '0', role: 'region', 'aria-label': 'Užklausos rezultatai' },
      h('table', { class: 'grid' }, head, body));
  }

  function buildResult(result, animate) {
    const meta = [h('span', { class: 'meta-pill' }, `${result.elapsedMs} ms`)];
    if (result.truncated) meta.push(h('span', { class: 'meta-pill warn' }, `Rodomi tik pirmieji ${result.rows.length}`));

    const summary = h('div', { class: 'result-summary' },
      h('strong', {}, recordsText(result.rows.length)),
      ...meta,
      result.rows.length > 0
        ? h('button', { type: 'button', class: 'btn quiet sm push', onclick: () => downloadCsv(result) }, 'Atsisiųsti CSV')
        : null);

    if (result.rows.length === 0) {
      return h('div', { class: 'result' }, summary,
        h('div', { class: 'notice' },
          h('p', {}, 'Pagal šį klausimą įrašų nerasta.'),
          q.mode === 'ask'
            ? h('p', { class: 'hint' }, 'Užklausa ieško tiksliai tokios reikšmės, kokia parašyta SQL. Patikrinkite, ar ji sutampa su duomenimis, pataisykite SQL ir spauskite „Vykdyti SQL“.')
            : null));
    }

    return h('div', { class: 'result' }, summary, resultTable(result, animate));
  }

  updateChrome();
  if (q.mode === 'create') renderAnswer();

  return {
    el,
    runSaved,
    focus: () => textarea.focus(),
    setScope(newDb) {
      q.scope = newDb;
      updateChrome();
    },
    setSuggestions(list) {
      suggestions = list;
      updateChrome();
    },
    /** Užpildo klausimo lauką (pvz., spustelėjus pasiūlymą), bet neišsiunčia. */
    prefill(text) {
      textarea.value = text;
      q.question = text;
      grow();
    },
    /** Perjungia į „Nauja bazė“ (jei toks veiksmas leidžiamas) ir perkelia žymeklį į lauką. */
    openCreate() {
      if (!modes.includes('create')) return;
      if (q.mode !== 'create') setMode('create');
      el.scrollIntoView({ behavior: 'smooth', block: 'start' });
      textarea.focus();
    },
  };
}

/** Istorijos sąrašas: paspaudus įrašą jis paleidžiamas iš naujo. */
export function historyList(items, { showDb, onPick }) {
  if (items.length === 0) {
    return h('p', { class: 'empty-line' }, 'Dar nieko neklausėte. Pirmasis klausimas atsiras čia.');
  }

  return h('ul', { class: 'history' }, ...items.map((item) =>
    h('li', {},
      h('button', { type: 'button', class: 'history-item', onclick: () => onPick(item) },
        h('span', { class: `status-dot ${item.status}`, title: statusText(item.status), 'aria-hidden': 'true' }),
        h('span', { class: 'history-q' }, item.question),
        showDb ? h('span', { class: 'history-db' }, item.db === '*' ? 'visos bazės' : item.db) : null,
        h('span', { class: 'history-sr sr-only' }, statusText(item.status))))));
}

export function statusText(status) {
  return {
    ok: 'Pavyko',
    repaired: 'Pavyko po pataisymo',
    error: 'Nepavyko',
    refused: 'Atsisakyta',
    api_error: 'DI paslauga nepasiekiama',
    proposed: 'Pakeitimas nepatvirtintas',
    applied: 'Pakeitimas įvykdytas',
    cancelled: 'Pakeitimas atšauktas',
  }[status] || status;
}
