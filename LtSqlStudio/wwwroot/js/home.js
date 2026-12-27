'use strict';

import {
  h, api, state, toast, run, dbLink, dbUrl, databasesText, tablesText,
  recordsText, formatSize, isAdmin,
} from './core.js';
import { icon, strata } from './ui.js';
import { spotlight } from './fx.js';
import { createQueryPanel, historyList } from './query.js';
import { mountCommandBar, exampleCommands } from './commands.js';
import { mountTemplateGallery } from './templates.js';

/* =====================================================================
   Pradžios puslapis: klausimas per visas vartotojo bazes (arba vieną
   pasirinktą), bazių „sluoksniai“ ir neseniai užduoti klausimai.
   ===================================================================== */

const GENERIC_ALL = [
  'Kiek įrašų yra kiekvienoje mano lentelėje?',
  'Kurioje mano duomenų bazėje daugiausia įrašų?',
];

const SAMPLE_QUESTIONS = [
  'Kiek klientų gyvena Kaune?',
  'Parodyk visus neapmokėtus užsakymus',
  'Kokia bendra užsakymų suma šiais metais?',
  'Kas daugiausiai išleido pinigų?',
];

// Pavyzdinės bazės duomenų keitimo užklausos (veikia tik atidarius konkrečią bazę; prieš keitimą visada prašoma patvirtinimo).
const SAMPLE_CHANGES = [
  'Pakeisk Jono Petraičio miestą į Vilnių',
  'Ištrink visus neapmokėtus užsakymus',
];

export function suggestionsFor(schema) {
  const names = schema.tables.map((t) => t.name.toLowerCase());
  if (names.includes('klientai') && names.includes('uzsakymai')) return [...SAMPLE_QUESTIONS.slice(0, 3), ...SAMPLE_CHANGES];
  const first = schema.tables[0];
  if (!first) return [];
  return [
    `Kiek įrašų yra lentelėje „${first.name}“?`,
    `Parodyk pirmus 10 įrašų iš lentelės „${first.name}“`,
  ];
}

export async function mountHome(view) {
  view.classList.add('home');
  view.replaceChildren(h('p', { class: 'loading-line' }, 'Kraunama…'));

  const [dbs, history] = await Promise.all([
    api('GET', '/api/databases'),
    api('GET', '/api/history?limit=8'),
  ]);

  const limitReached = !isAdmin() && dbs.length >= state.limits.maxDatabases && state.limits.maxDatabases > 0;
  const tableCount = dbs.reduce((sum, db) => sum + db.tableCount, 0);
  const rowCount = dbs.reduce((sum, db) => sum + db.rowCount, 0);

  const owner = state.as ? state.asName : state.user.username;
  const goTo = (name) => { location.hash = dbLink(name, 'tables').slice(1); };

  async function createSample() {
    await run(async () => {
      const created = await api('POST', '/api/databases/sample');
      toast('Pavyzdinė duomenų bazė sukurta. Pabandykite ką nors paklausti.');
      location.hash = dbLink(created.name).slice(1);
    });
  }

  // ---------- Neturi nė vienos bazės ----------

  if (dbs.length === 0) {
    // Pirmoji bazė kuriama tame pačiame DI skydelyje: pavadinimas, tada stulpeliai ir eilutės.
    const firstPanel = createQueryPanel({ db: null, modes: ['create'], onCreated: goTo });

    view.replaceChildren(
      h('section', { class: 'welcome with-panel' },
        h('div', { class: 'welcome-art', 'aria-hidden': 'true' }, strata({ name: 'pradzia', tableCount: 3, rowCount: 90, tableRows: [40, 12, 90] })),
        h('div', { class: 'welcome-copy' },
          h('h1', {}, `Sveiki, ${owner}.`),
          h('p', { class: 'lead' }, 'Sukurkite pirmąją duomenų bazę: įveskite jos pavadinimą, o tada nurodykite, kiek joje bus stulpelių ir eilučių. Paskui klauskite apie duomenis paprasta lietuvių kalba.'),
          firstPanel.el,
          h('div', { class: 'actions' },
            h('button', { type: 'button', class: 'btn ghost', onclick: createSample }, 'Arba išbandykite su pavyzdžiu')))),
      h('section', { class: 'block' },
        h('header', { class: 'block-head' }, h('h2', {}, 'Arba pradėkite nuo paruošto šablono')),
        await mountTemplateGallery()));
    return;
  }

  // ---------- Klausimų skydelis ----------

  let scope = null;
  const panel = createQueryPanel({
    db: null,
    suggestions: allSuggestions(dbs),
    onAnswered: reloadHistory,
    modes: ['ask', 'sql', 'create'],
    onCreated: goTo,
  });

  const scopeBar = h('div', { class: 'scope-bar', role: 'group', 'aria-label': 'Kur ieškoti' });

  function paintScope() {
    const choices = [{ name: null, label: `Visos bazės`, count: dbs.length }, ...dbs.map((d) => ({ name: d.name, label: d.name }))];
    scopeBar.replaceChildren(...choices.map((choice) =>
      h('button', {
        type: 'button', class: 'scope-pill' + (choice.name === null ? ' all' : ''),
        'aria-pressed': String(scope === choice.name),
        onclick: () => selectScope(choice.name),
      }, choice.label, choice.count !== undefined ? h('span', { class: 'pill-count' }, String(choice.count)) : null)));
  }

  async function selectScope(name) {
    scope = name;
    paintScope();
    panel.setScope(name);

    if (name === null) {
      panel.setSuggestions(allSuggestions(dbs));
      return;
    }

    try {
      const schema = await api('GET', `${dbUrl(name)}/schema`);
      if (scope === name) panel.setSuggestions(suggestionsFor(schema));
    } catch {
      panel.setSuggestions([]);
    }
  }

  // ---------- Istorija ----------

  const historyBox = h('div', { class: 'history-box' });

  function paintHistory(items) {
    historyBox.replaceChildren(historyList(items, {
      showDb: true,
      onPick: (item) => {
        panel.runSaved(item);
        panel.el.scrollIntoView({ behavior: 'smooth', block: 'start' });
      },
    }));
  }

  async function reloadHistory() {
    try {
      paintHistory(await api('GET', '/api/history?limit=8'));
    } catch { /* istorija nėra svarbi – klaidos nerodome */ }
  }

  paintScope();
  paintHistory(history);

  // Komandų juosta pradžios puslapyje: kurti sistemas pagal šabloną ar aprašymą.
  const systemsBar = mountCommandBar({
    db: null,
    examples: exampleCommands(null),
    placeholder: 'Aprašykite sistemą, pvz.: sukurk bibliotekos sistemą',
  });

  // ---------- Bazių kortelės ----------

  const cards = dbs.map((db) => {
    const card = h('a', { class: 'db-card', href: dbLink(db.name) },
      h('div', { class: 'db-art' }, strata(db)),
      h('div', { class: 'db-body' },
        h('h3', {}, db.name),
        h('p', { class: 'db-meta' },
          h('span', {}, tablesText(db.tableCount)),
          h('span', {}, recordsText(db.rowCount)),
          h('span', {}, formatSize(db.sizeBytes)))));
    return spotlight(card);
  });

  const newTile = h('button', {
    type: 'button', class: 'db-card db-new', disabled: limitReached || undefined,
    onclick: () => panel.openCreate(),
  },
  h('span', { class: 'plus', 'aria-hidden': 'true' }, icon('plus', 26)),
  h('span', {}, 'Nauja duomenų bazė'),
  limitReached ? h('small', {}, `Pasiektas limitas (${state.limits.maxDatabases})`) : null);

  view.replaceChildren(
    h('section', { class: 'ask-hero' },
      h('div', { class: 'ask-copy' },
        h('h1', {}, state.as ? `Vartotojo „${owner}“ duomenys` : `Labas, ${owner}.`),
        h('p', { class: 'lead' },
          `${state.as ? 'Vartotojas turi' : 'Turite'} ${databasesText(dbs.length)}, ${tablesText(tableCount)} ir ${recordsText(rowCount)}. ` +
          'Atidarykite duomenų bazę ir valdykite ją komandomis (rašydami arba sakydami), arba sukurkite naują sistemą.'))),

    h('section', { class: 'block' },
      h('header', { class: 'block-head' },
        h('h2', {}, 'Mano duomenų bazės'),
        h('div', { class: 'actions' },
          dbs.some((d) => d.name === 'pavyzdys') ? null
            : h('button', { type: 'button', class: 'btn ghost sm', onclick: createSample }, 'Pridėti pavyzdinę'))),
      h('div', { class: 'db-grid' }, ...cards, newTile)),

    h('section', { class: 'block' },
      h('header', { class: 'block-head' }, h('h2', {}, 'Naujos informacinės sistemos')),
      systemsBar.el,
      await mountTemplateGallery()),

    h('section', { class: 'block' },
      h('header', { class: 'block-head' }, h('h2', {}, 'Laisvi klausimai apie duomenis')),
      h('div', { class: 'ask-hero' }, scopeBar, panel.el)),

    h('section', { class: 'block' },
      h('header', { class: 'block-head' }, h('h2', {}, 'Neseniai klausta')),
      historyBox));

  function allSuggestions(list) {
    const withSample = list.some((d) => d.name === 'pavyzdys');
    return withSample ? [...SAMPLE_QUESTIONS.slice(0, 3), ...GENERIC_ALL] : GENERIC_ALL;
  }
}
