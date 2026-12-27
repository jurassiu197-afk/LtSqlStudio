'use strict';

import {
  h, api, dbUrl, toast, openDialog, field, recordsText, highlightSql, formatCell, dbLink, typeLabel,
} from './core.js';
import { icon } from './ui.js';
import { createVoice } from './voice.js';
import { reportCard, downloadCsvFile } from './report.js';

/* =====================================================================
   Komandų juosta: vartotojas rašo arba sako komandą lietuviškai
   (pvz., „sukurk naują įrašą“, „išfiltruok rugsėjo mėn. įrašus“).
   Serveris komandą atpažįsta ir patikrina, o čia ji įvykdoma sąsajoje:
   atidaroma forma, pritaikomas filtras, parodoma ataskaita ar
   patvirtinimo kortelė.
   ===================================================================== */

const AUTO_KEY = 'ltsql.voiceAutoRun';

function readAuto() {
  try { return localStorage.getItem(AUTO_KEY) !== '0'; } catch { return true; }
}

function writeAuto(on) {
  try { localStorage.setItem(AUTO_KEY, on ? '1' : '0'); } catch { /* nesvarbu */ }
}

/** Pavyzdinės komandos pagal pirmą lentelę, kad vartotojas matytų, ką galima pasakyti. */
export function exampleCommands(schema) {
  const first = schema && schema.tables[0];
  if (!first) {
    return ['Sukurk bibliotekos sistemą', 'Sukurk sandėlio sistemą', 'Sukurk sistemą šunų prieglaudai', 'Pagalba'];
  }

  const data = first.columns.filter((c) => !c.isPrimaryKey);
  const date = data.find((c) => c.type === 'DATE');
  const number = data.find((c) => c.type === 'REAL') || data.find((c) => c.type === 'INTEGER');
  const preferred = ['miestas', 'kategorija', 'busena', 'tipas', 'skyrius', 'zanras', 'klase', 'dalykas', 'produktas'];
  const text = data.find((c) => c.type === 'TEXT' && preferred.includes(c.name.toLowerCase())) || data.find((c) => c.type === 'TEXT');

  const list = [`Sukurk naują įrašą`];
  if (date) list.push('Išfiltruok rugsėjo mėn. įrašus');
  if (number) list.push(`Surikiuok pagal ${number.name} nuo didžiausios`);
  if (date && number) list.push(`Ataskaita: ${number.name} pagal mėnesį`);
  else if (text) list.push(`Ataskaita: kiek įrašų pagal stulpelį ${text.name}`);
  list.push('Atsisiųsk CSV', 'Pagalba');
  return list.slice(0, 6);
}

// ---------- Pagalbinės kortelės ----------

const KINDS = {
  delete: { badge: 'Trynimas', title: 'Ištrinti įrašus?', ok: 'Taip, ištrinti', past: 'Ištrinta' },
  update: { badge: 'Keitimas', title: 'Pakeisti įrašus?', ok: 'Taip, pakeisti', past: 'Pakeista' },
  insert: { badge: 'Pridėjimas', title: 'Pridėti įrašus?', ok: 'Taip, pridėti', past: 'Pridėta' },
};

function miniTable(result) {
  const numeric = result.columns.map((_, i) =>
    result.rows.some((r) => r[i] !== null) && result.rows.every((r) => r[i] === null || typeof r[i] === 'number'));

  return h('div', { class: 'table-wrap', tabindex: '0', role: 'region', 'aria-label': 'Rezultatai' },
    h('table', { class: 'grid' },
      h('thead', {}, h('tr', {}, ...result.columns.map((name, i) => h('th', { class: numeric[i] ? 'num' : '', scope: 'col' }, name)))),
      h('tbody', {}, ...result.rows.map((row) =>
        h('tr', {}, ...row.map((value, i) => h('td', { class: numeric[i] ? 'num' : '' }, formatCell(value))))))));
}

/** Pakeitimo kortelė: duomenys nekeičiami, kol vartotojas nepatvirtina. */
function changeCard(res, { onApplied }) {
  const change = res.change;
  const kind = KINDS[change.kind] || KINDS.update;
  const holder = h('div', { class: 'cmd-card-holder' });

  function pending() {
    const nothing = change.affectedRows === 0;
    return h('section', { class: `change-card kind-${change.kind}`, 'aria-label': 'Pakeitimas laukia patvirtinimo' },
      h('header', { class: 'change-head' },
        h('span', { class: 'change-badge' }, kind.badge),
        h('h3', {}, 'Pakeitimas dar neįvykdytas')),
      h('p', { class: 'change-sum' }, res.message),
      change.affectsAllRows
        ? h('p', { class: 'change-warn' }, 'Nėra sąlygos, todėl bus paveiktos visos lentelės eilutės.')
        : null,
      change.preview && change.preview.rows.length > 0
        ? h('div', { class: 'change-preview' },
          h('p', { class: 'hint' }, change.preview.truncated
            ? `Dabar šios eilutės (rodomos pirmosios ${change.preview.rows.length}):`
            : 'Dabar šios eilutės:'),
          miniTable(change.preview))
        : null,
      h('details', { class: 'sql-details' },
        h('summary', {}, 'Rodyti vykdomą SQL'),
        h('pre', { class: 'sql-view', tabindex: '0' }, h('code', {}, highlightSql(change.sql)))),
      h('p', { class: 'hint' }, 'Programa pati sudarė šią užklausą iš jūsų komandos. Patvirtinti galima 10 minučių.'),
      h('div', { class: 'change-actions' },
        h('button', { type: 'button', class: 'btn ghost', onclick: cancel }, 'Atšaukti'),
        h('button', {
          type: 'button', class: change.kind === 'delete' ? 'btn danger' : 'btn primary',
          disabled: nothing || undefined, onclick: confirm,
        }, 'Patvirtinti…')));
  }

  async function confirm() {
    let applied = null;
    const ok = await openDialog({
      title: kind.title,
      okLabel: kind.ok,
      danger: change.kind === 'delete' || change.affectsAllRows,
      body: [
        h('p', {}, res.message),
        change.affectsAllRows ? h('p', { class: 'change-warn' }, 'Bus paveiktos visos lentelės eilutės.') : null,
        h('p', { class: 'hint' }, change.kind === 'delete' ? 'Ištrintų įrašų atkurti negalima.' : 'Pakeitimą įvykdysime tik dabar.'),
      ],
      onSubmit: async () => { applied = await api('POST', `/api/changes/${encodeURIComponent(change.id)}/apply`); },
    });
    if (!ok || !applied) return;

    const text = `${kind.past} ${recordsText(applied.affectedRows)}${applied.table ? ` lentelėje „${applied.table}“` : ''}.`;
    holder.replaceChildren(h('div', { class: 'notice change-done', role: 'status' }, h('strong', {}, text)));
    toast(text);
    onApplied();
  }

  async function cancel() {
    holder.replaceChildren(h('div', { class: 'notice', role: 'status' }, 'Pakeitimas atšauktas. Duomenys nepakeisti.'));
    try { await api('DELETE', `/api/changes/${encodeURIComponent(change.id)}`); } catch { /* jau negalioja */ }
  }

  holder.append(pending());
  return holder;
}

/** Atsakymas į laisvą klausimą (komandos neapėmė): paaiškinimas, rezultatas, SQL. */
function askCard(ask) {
  if (ask.sql === null || ask.sql === undefined) {
    return h('div', { class: 'notice' }, h('p', {}, ask.explanation || 'Šio klausimo nepavyko paversti užklausa.'));
  }
  if (ask.error) {
    return h('div', { class: 'notice error', role: 'alert' }, h('p', {}, ask.error));
  }

  const result = ask.result;
  return h('section', { class: 'ask-card' },
    ask.explanation ? h('p', { class: 'gloss-note' }, ask.explanation) : null,
    result
      ? h('div', { class: 'result' },
        h('div', { class: 'result-summary' },
          h('strong', {}, recordsText(result.rows.length)),
          h('span', { class: 'meta-pill' }, `${result.elapsedMs} ms`),
          result.rows.length > 0
            ? h('button', {
              type: 'button', class: 'btn quiet sm push',
              onclick: () => downloadCsvFile(result.columns, result.rows, 'rezultatai.csv'),
            }, 'Atsisiųsti CSV')
            : null),
        result.rows.length > 0 ? miniTable(result) : h('div', { class: 'notice' }, 'Įrašų nerasta.'))
      : null,
    h('details', { class: 'sql-details' },
      h('summary', {}, 'Rodyti sugeneruotą SQL (tik skaitymas)'),
      h('pre', { class: 'sql-view', tabindex: '0' }, h('code', {}, highlightSql(ask.sql)))));
}

function helpCard(items, { onPick }) {
  return h('section', { class: 'help-card', 'aria-label': 'Kokias komandas galima naudoti' },
    h('div', { class: 'help-grid' }, ...items.map((group) =>
      h('div', { class: 'help-group' },
        h('h4', {}, group.title),
        h('p', { class: 'hint' }, group.description),
        h('ul', {}, ...group.examples.map((text) =>
          h('li', {}, h('button', { type: 'button', class: 'example-link', onclick: () => onPick(text) }, `„${text}“`))))))));
}

// ---------- Sistemos kūrimo dialogas ----------

/**
 * Dialogas, kuriame vartotojas mato, ką programa sukurs (lentelės, stulpeliai, pavyzdinių įrašų kiekis),
 * gali pakeisti pavadinimą ir patvirtinti.
 * @param {{ title: string, description?: string, name: string, tables: { name: string, columns: string[], rows: number }[],
 *           submit: (name: string) => Promise<{ name: string }> }} options
 */
export async function openSystemDialog({ title, description, name, tables, submit }) {
  const nameInput = h('input', { type: 'text', maxlength: '63', autocomplete: 'off', value: name, 'aria-label': 'Duomenų bazės pavadinimas' });
  let created = null;

  const list = h('div', { class: 'sys-tables' }, ...tables.map((t) =>
    h('div', { class: 'sys-table' },
      h('h4', {}, t.name, h('span', { class: 'count' }, t.rows > 0 ? `${recordsText(t.rows)}` : 'be pavyzdinių įrašų')),
      h('p', {}, t.columns.join(', ')))));

  const ok = await openDialog({
    title: `Nauja sistema: ${title}`,
    okLabel: 'Sukurti sistemą',
    wide: true,
    body: [
      description ? h('p', {}, description) : null,
      list,
      field('Duomenų bazės pavadinimas', nameInput, 'Raidės, skaičiai ir pabraukimas; negali prasidėti skaičiumi.'),
      h('p', { class: 'hint' }, 'Pavyzdiniai duomenys yra išgalvoti. Juos galėsite keisti ar ištrinti, o lenteles papildyti.'),
    ],
    onSubmit: async () => { created = await submit(nameInput.value.trim()); },
  });

  if (ok && created) {
    toast(`Sistema „${created.name}“ sukurta.`);
    location.hash = dbLink(created.name, 'tables').slice(1);
  }
  return ok;
}

/** Serverio pasiūlytą sistemą (komanda „sukurk ... sistemą“) paverčia dialogo parametrais. */
function proposalDialog(proposal) {
  const { spec } = proposal;
  return openSystemDialog({
    title: spec.title || proposal.suggestedName,
    description: spec.description,
    name: proposal.suggestedName,
    tables: spec.tables.map((t) => ({ name: t.name, columns: t.columns.map((c) => c.name), rows: (t.rows || []).length })),
    submit: (name) => api('POST', '/api/databases/system', { name, tables: spec.tables }),
  });
}

// ---------- Komandų juosta ----------

/**
 * @param {object} options
 * @param {string|null} options.db  duomenų bazė; null – pradžios puslapis (galima tik kurti sistemas ir gauti pagalbą)
 * @param {() => Promise<object|null>} [options.getController]  grąžina lentelių valdiklį (parodo skirtuką „Lentelės“)
 * @param {() => object|null} [options.peekView]  dabar rodomas vaizdas (lentelė, filtras, rikiavimas) arba null
 * @param {() => void} [options.onDataChanged]  iškviečiama po patvirtinto duomenų pakeitimo
 * @param {() => void} [options.onStructureChanged]  po naujos lentelės ar stulpelio
 * @param {string[]} [options.examples]
 */
export function mountCommandBar({
  db = null, getController = async () => null, peekView = () => null, onDataChanged = () => {},
  onStructureChanged = () => {}, examples = [], placeholder,
}) {
  const url = db ? `${dbUrl(db)}/command` : '/api/command';
  const history = [];
  let historyIndex = -1;
  let busy = false;
  let auto = readAuto();

  const input = h('input', {
    type: 'text', id: 'cmdInput', class: 'cmd-input', autocomplete: 'off', spellcheck: 'false', maxlength: '500',
    placeholder: placeholder || 'Parašykite arba pasakykite komandą, pvz.: išfiltruok rugsėjo mėn. įrašus',
    'aria-label': 'Komanda lietuviškai',
  });

  const status = h('p', { class: 'cmd-status', role: 'status', 'aria-live': 'polite' });
  const output = h('div', { class: 'cmd-output' });
  const chips = h('div', { class: 'cmd-examples' });

  const send = h('button', { type: 'submit', class: 'btn primary cmd-send' }, icon('send', 16), h('span', {}, 'Vykdyti'));

  // ---------- Balsas ----------

  const voice = createVoice({
    onInterim: (text) => { input.value = text; },
    onFinal: (text) => {
      input.value = text;
      if (auto) submit(text);
      else input.focus();
    },
    onState: (on) => {
      mic.classList.toggle('listening', on);
      mic.setAttribute('aria-pressed', String(on));
      mic.title = on ? 'Klausau… spauskite, kad sustabdytumėte' : 'Pasakyti komandą balsu';
      if (on) setStatus('Klausau… pasakykite komandą lietuviškai.', 'listening');
      else if (status.dataset.kind === 'listening') setStatus('');
    },
    onError: (message) => setStatus(message, 'error'),
  });

  const mic = h('button', {
    type: 'button', class: 'cmd-mic', 'aria-pressed': 'false', disabled: voice.supported ? undefined : true,
    title: voice.supported
      ? 'Pasakyti komandą balsu'
      : 'Balso valdymas veikia Chrome, Edge ir Safari naršyklėse',
    'aria-label': 'Pasakyti komandą balsu',
    onclick: () => {
      if (busy) return;
      input.value = '';
      voice.toggle();
    },
  }, icon('mic', 20));

  const autoBox = h('input', {
    type: 'checkbox', id: 'cmdAuto', checked: auto ? true : undefined,
    onchange: (e) => { auto = e.target.checked; writeAuto(auto); },
  });

  // ---------- Būsena ----------

  function setStatus(text, kind = '') {
    status.textContent = text;
    status.dataset.kind = kind;
    status.className = 'cmd-status' + (kind ? ` is-${kind}` : '');
  }

  function setBusy(on) {
    busy = on;
    send.disabled = on;
    input.disabled = on;
    mic.disabled = on || !voice.supported ? true : undefined;
    form.classList.toggle('busy', on);
    if (on) setStatus('Atpažįstu komandą…', 'busy');
  }

  function show(...nodes) {
    output.replaceChildren(...nodes.filter(Boolean));
  }

  // ---------- Vykdymas ----------

  async function submit(raw) {
    const text = String(raw ?? input.value).trim();
    if (!text || busy) return;

    voice.stop();
    history.unshift(text);
    historyIndex = -1;
    setBusy(true);

    try {
      const view = db ? peekView() : null;
      const body = { text };
      if (view && view.table) {
        body.table = view.table;
        if (view.filter) body.filter = view.filter;
        if (view.sort) body.sort = view.sort;
      }

      const res = await api('POST', url, body);
      setBusy(false);
      input.value = '';
      await apply(res);
    } catch (e) {
      setBusy(false);
      setStatus('', '');
      show(h('div', { class: 'notice error', role: 'alert' }, e.message));
    } finally {
      if (busy) setBusy(false);
      input.focus();
    }
  }

  function say(message, kind = 'ok') {
    setStatus(message, kind);
  }

  /** Atlieka tai, ką nurodė serveris (serveris jau patikrino komandą pagal schemą). */
  async function apply(res) {
    show();
    switch (res.command) {
      case 'open_table': {
        const controller = await getController();
        if (controller) await controller.showTable(res.table);
        say(res.message);
        break;
      }

      case 'filter': {
        const controller = await getController();
        if (controller) await controller.showTable(res.table, { filter: res.filter, sort: res.sort, limit: res.limit });
        say(res.message, res.matches === 0 ? 'warn' : 'ok');
        break;
      }

      case 'clear_filter': {
        const controller = await getController();
        if (controller) {
          const view = controller.getView();
          if (res.table && view.table !== res.table) await controller.showTable(res.table);
          else await controller.patchView({ filter: null, limit: null });
        }
        say(res.message);
        break;
      }

      case 'sort': {
        const controller = await getController();
        if (controller) {
          const view = controller.getView();
          if (res.table && view.table !== res.table) await controller.showTable(res.table, { sort: res.sort, limit: res.limit });
          else await controller.patchView({ sort: res.sort, limit: res.limit });
        }
        say(res.message);
        break;
      }

      case 'open_form': {
        const controller = await getController();
        say(res.message);
        if (controller) await controller.openNewForm(res.table, res.values || {});
        break;
      }

      case 'edit_form': {
        const controller = await getController();
        say(res.message);
        if (controller) await controller.openEditForm(res.table, res.rowId, res.values || {});
        break;
      }

      case 'change': {
        say('');
        show(changeCard(res, {
          onApplied: async () => {
            const controller = await getController(false);
            if (controller) await controller.refresh();
            onDataChanged();
          },
        }));
        break;
      }

      case 'update_records':
      case 'delete_records':
        say(res.message, 'warn');
        break;

      case 'report':
        say(res.message);
        show(reportCard(res.report, { onClose: () => show() }));
        break;

      case 'create_system':
        say(res.message);
        await proposalDialog(res.system);
        break;

      case 'create_table': {
        say(res.message);
        const ok = await openDialog({
          title: 'Nauja lentelė',
          okLabel: 'Sukurti lentelę',
          body: [
            h('p', {}, res.message),
            h('ul', { class: 'plain-list' }, ...res.newTable.columns.map((c) =>
              h('li', {}, `${c.name} – ${typeLabel({ type: c.type })}`))),
            h('p', { class: 'hint' }, 'Stulpelis „id“ sukuriamas automatiškai.'),
          ],
          onSubmit: () => api('POST', `${dbUrl(db)}/tables`, res.newTable),
        });
        if (ok) {
          toast(`Lentelė „${res.newTable.name}“ sukurta.`);
          const controller = await getController();
          if (controller) {
            await controller.refresh();
            await controller.showTable(res.newTable.name);
          }
          onStructureChanged();
        }
        break;
      }

      case 'add_column': {
        say(res.message);
        const ok = await openDialog({
          title: 'Naujas stulpelis',
          okLabel: 'Pridėti stulpelį',
          body: [h('p', {}, res.message)],
          onSubmit: () => api('POST', `${dbUrl(db)}/tables/${encodeURIComponent(res.newColumn.table)}/columns`,
            { name: res.newColumn.name, type: res.newColumn.type }),
        });
        if (ok) {
          toast('Stulpelis pridėtas.');
          const controller = await getController();
          if (controller) await controller.refresh();
          onStructureChanged();
        }
        break;
      }

      case 'export': {
        const controller = await getController();
        say(res.message);
        if (controller) await controller.exportView(res.format === 'print' ? 'print' : 'csv');
        break;
      }

      case 'help':
        say(res.message);
        show(helpCard(res.help, { onPick: (text) => { input.value = text; input.focus(); } }));
        break;

      case 'ask':
        say(res.message || 'Atsakymas į klausimą:');
        show(askCard(res.ask));
        break;

      default:
        // clarify: serveris paaiškina, ko trūksta
        say(res.message, 'warn');
    }
  }

  // ---------- Forma ----------

  const form = h('form', {
    class: 'cmd-form', role: 'search', 'aria-label': 'Komandų juosta',
    onsubmit: (e) => { e.preventDefault(); submit(); },
  },
  mic, input, send);

  input.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowUp' && history.length > 0) {
      e.preventDefault();
      historyIndex = Math.min(history.length - 1, historyIndex + 1);
      input.value = history[historyIndex];
    } else if (e.key === 'ArrowDown' && historyIndex >= 0) {
      e.preventDefault();
      historyIndex -= 1;
      input.value = historyIndex >= 0 ? history[historyIndex] : '';
    } else if (e.key === 'Escape') {
      input.value = '';
    }
  });

  function paintExamples(list) {
    chips.replaceChildren(...list.map((text) =>
      h('button', { type: 'button', class: 'chip', onclick: () => { input.value = text; submit(text); } }, text)));
  }
  paintExamples(examples);

  const hint = voice.supported
    ? h('label', { class: 'cmd-auto', for: 'cmdAuto' }, autoBox, 'Mikrofonu pasakytą komandą vykdyti iškart')
    : h('span', { class: 'hint' }, 'Balso valdymas veikia Chrome, Edge ir Safari naršyklėse.');

  const el = h('section', { class: 'cmd-bar', 'aria-label': 'Valdymas komandomis' },
    form,
    h('div', { class: 'cmd-meta' }, chips, hint),
    status,
    output);

  return {
    el,
    focus: () => input.focus(),
    setExamples: paintExamples,
    run: (text) => { input.value = text; return submit(text); },
  };
}

